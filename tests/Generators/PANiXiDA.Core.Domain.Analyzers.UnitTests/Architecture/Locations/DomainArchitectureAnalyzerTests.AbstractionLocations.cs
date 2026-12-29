using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string AbstractionLocationRule = "PDOMAIN030";
    private const string AbstractionsNamespace = "namespace Sample.Domain.Abstractions;";

    [Theory(DisplayName = "Abstractions support interfaces, abstract classes, static classes and delegates")]
    [InlineData("public interface IClock;", "IClock.cs")]
    [InlineData("public interface IClock<T>;", "IClock.cs")]
    [InlineData("public abstract class Clock;", "Clock.cs")]
    [InlineData("public abstract record Clock;", "Clock.cs")]
    [InlineData("public static class Clock;", "Clock.cs")]
    [InlineData("public delegate void Tick();", "Tick.cs")]
    public async Task Abstractions_Should_AcceptSupportedDeclarations_When_FilesMatch(string declaration, string file)
    {
        var compilation = CreateLocationCompilation(AbstractionsNamespace + "\n" + declaration, "Abstractions/" + file);

        Assert.Empty(await AnalyzeAbstractionsAsync(compilation));
    }

    [Theory(DisplayName = "Concrete declarations are rejected in Abstractions")]
    [InlineData("public sealed class Clock;")]
    [InlineData("public readonly record struct Clock;")]
    [InlineData("public enum Clock { Unknown }")]
    public async Task Abstractions_Should_RejectConcreteDeclarations_When_TheirFilesMatch(string declaration)
    {
        var compilation = CreateLocationCompilation(AbstractionsNamespace + "\n" + declaration, "Abstractions/Clock.cs");

        AssertLocation(await AnalyzeAbstractionsAsync(compilation), AbstractionLocationRule, "interface, abstract class, static class, or delegate");
    }

    [Theory(DisplayName = "The namespace and the directory both enforce the layout convention")]
    [InlineData("namespace Sample.Domain.Abstractions;", "Features/IClock.cs", "Abstractions/IClock.cs")]
    [InlineData("namespace Sample.Domain.Abstractions.Timing;", "Abstractions/IClock.cs", "Abstractions/Timing/IClock.cs")]
    [InlineData("namespace Sample.Domain.Abstractions;", "Abstractions/Other.cs", "Abstractions/IClock.cs")]
    [InlineData("namespace Sample.Domain.Features;", "Abstractions/IClock.cs", "must use an Abstractions namespace")]
    [InlineData("namespace Sample.Domain.abstractions;", "abstractions/IClock.cs", "must use an Abstractions namespace")]
    [InlineData("namespace Foreign.Abstractions;", "Abstractions/IClock.cs", "must start with 'Sample.Domain.'")]
    [InlineData("", "Abstractions/IClock.cs", "must use an Abstractions namespace")]
    public async Task Abstractions_Should_RequirePhysicalPathAndNamespace_When_OneIsIncorrect(
        string declaration, string file, string message)
    {
        var compilation = CreateLocationCompilation(declaration + "\npublic interface IClock;", file);

        AssertLocation(await AnalyzeAbstractionsAsync(compilation), AbstractionLocationRule, message);
    }

    [Fact(DisplayName = "An Abstractions file must contain a declaration")]
    public async Task Abstractions_Should_RequireAnAbstraction_When_FileOnlyContainsANamespace()
    {
        var compilation = CreateLocationCompilation(AbstractionsNamespace, "Abstractions/Empty.cs");

        AssertLocation(await AnalyzeAbstractionsAsync(compilation), AbstractionLocationRule, "must declare an abstraction");
    }

    [Fact(DisplayName = "A second declaration in a matching file still needs its own matching name")]
    public async Task Abstractions_Should_CheckEveryDeclaration_When_SeveralTypesShareAFile()
    {
        const string source = """
            namespace Sample.Domain.Abstractions;
            public interface IClock;
            public interface IClock<T>;
            public interface IExtra;
            """;
        var compilation = CreateLocationCompilation(source, "Abstractions/IClock.cs");

        AssertLocation(await AnalyzeAbstractionsAsync(compilation), AbstractionLocationRule, "Abstractions/IExtra.cs");
    }

    [Theory(DisplayName = "Every authored partial declaration must reside in its matching file")]
    [InlineData("Abstractions/IClock.Part.cs")]
    [InlineData("Other/IClock.cs")]
    public async Task Abstractions_Should_CheckEachAuthoredPart_When_ATypeAlreadyHasAMatchingFile(string file)
    {
        const string source = AbstractionsNamespace + "\npublic partial interface IClock;";
        var compilation = AddLocationSource(CreateLocationCompilation(source, "Abstractions/IClock.cs"), source, file);

        var diagnostics = await AnalyzeAbstractionsAsync(compilation);

        AssertLocation(diagnostics, AbstractionLocationRule, "Abstractions/IClock.cs");
        Assert.EndsWith(file, diagnostics[0].Location.SourceTree!.FilePath, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Generated files can complete partial declarations without needing matching filenames")]
    public async Task Abstractions_Should_UseTheCombinedType_When_ASeparateFileProvidesTheAbstractModifier()
    {
        const string authored = AbstractionsNamespace + "\npublic partial class Clock;";
        const string generated = AbstractionsNamespace + "\npublic abstract partial class Clock;";
        var compilation = AddLocationSource(CreateLocationCompilation(authored, "Abstractions/Clock.cs"), generated, "Abstractions/Clock.g.cs");

        Assert.Empty(await AnalyzeAbstractionsAsync(compilation));
    }

    [Fact(DisplayName = "An Abstractions folder rejects a concrete declaration with the wrong namespace")]
    public async Task Abstractions_Should_RejectTypeAndNamespace_When_AConcreteTypeIsPlacedInTheFolder()
    {
        const string source = "namespace Sample.Domain.Features; public sealed class Clock;";
        var compilation = CreateLocationCompilation(source, "Abstractions/Clock.cs");

        var messages = (await AnalyzeAbstractionsAsync(compilation)).Select(diagnostic => diagnostic.GetMessage()).ToArray();

        Assert.Equal(2, messages.Length);
        Assert.Contains(messages, message => message.Contains("interface, abstract class, static class, or delegate", StringComparison.Ordinal));
        Assert.Contains(messages, message => message.Contains("must use an Abstractions namespace", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "Domain abstraction layout ignores build output and other project layers")]
    [InlineData("Sample.Domain", "bin/Abstractions/Clock.cs")]
    [InlineData("Sample.Domain", "obj/Abstractions/Clock.cs")]
    [InlineData("Sample.Domain", "Outside.cs")]
    [InlineData("Sample.Domain", "Abstractions/Clock.csx")]
    [InlineData("Sample.Application", "Abstractions/Clock.cs")]
    [InlineData("Sample.Infrastructure", "Abstractions/Clock.cs")]
    public async Task Abstractions_Should_SkipSources_When_TheRuleDoesNotApply(string assembly, string path)
    {
        var compilation = CreateLocationCompilation("public sealed class Clock;", path).WithAssemblyName(assembly);

        Assert.Empty(await AnalyzeAbstractionsAsync(compilation));
    }

    [Fact(DisplayName = "Block namespaces are evaluated from their individual segments")]
    public async Task Abstractions_Should_AcceptBlockNamespaces_When_PathsMatchNestedScopes()
    {
        const string source = """
            namespace Sample.Domain
            {
                namespace @Abstractions.Timing
                {
                    public interface IClock;
                }
            }
            """;
        var compilation = CreateLocationCompilation(source, "Abstractions/Timing/IClock.cs");

        Assert.Empty(await AnalyzeAbstractionsAsync(compilation));
    }

    [Fact(DisplayName = "A linked declaration in an Abstractions namespace still needs a project-relative path")]
    public async Task Abstractions_Should_RequireAFileInTheProject_When_ADeclarationIsLinked()
    {
        var compilation = CreateCompilation(AbstractionsNamespace + "\npublic interface IClock;",
            DomainAssembly, "/workspace/Shared/Abstractions/IClock.cs");

        AssertLocation(await AnalyzeAbstractionsAsync(compilation), AbstractionLocationRule, "Abstractions/IClock.cs");
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAbstractionsAsync(CSharpCompilation compilation)
    {
        var diagnostics = await AnalyzeAsync(compilation, options: new AnalyzerOptions([], new LocationOptionsProvider()));
        return [.. diagnostics.Where(diagnostic => diagnostic.Id == AbstractionLocationRule)];
    }
}
