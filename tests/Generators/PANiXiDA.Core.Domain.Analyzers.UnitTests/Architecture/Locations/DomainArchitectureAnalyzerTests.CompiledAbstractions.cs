using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Source generated abstractions are checked without imposing a file layout")]
    [InlineData(true, null)]
    [InlineData(true, LocationProject + "custom-output")]
    [InlineData(false, null)]
    [InlineData(false, LocationProject + "custom-output/generated")]
    public async Task Abstractions_Should_CheckTypeKind_When_AnIncrementalGeneratorAddsTypes(bool includeHeader, string? baseDirectory)
    {
        const string source = """
            namespace Sample.Domain.Abstractions.Time;

            public interface IClock;
            public abstract class Clock
            {
                private sealed class Nested;
            }
            public static class ClockDefaults;
            public delegate void Tick();
            """;
        var outputPath = baseDirectory is null ? null : Path.GetFullPath(baseDirectory);
        var driverOptions = new GeneratorDriverOptions(baseDirectory: outputPath);
        var compilation = RunGenerator(CreateLocationCompilation("", "Outside.cs"), new ConventionGenerator(source, includeHeader), driverOptions);

        var diagnostic = Assert.Single(await AnalyzeAbstractionsAsync(compilation));

        Assert.Contains("Clock.Nested", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.EndsWith("ConventionOutput.cs", diagnostic.Location.SourceTree!.FilePath, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Compiled generated files are checked by their namespace segment")]
    [InlineData("Sample.Domain.Abstractions", "Generated/Clock.g.cs", true)]
    [InlineData("Sample.Domain.Abstractions", "Generated/Clock.cs", true)]
    [InlineData("Sample.Domain.Abstractions", "obj/Clock.g.cs", true)]
    [InlineData("Sample.Domain.Abstractions", "bin/Clock.g.cs", true)]
    [InlineData("Sample.Domain.AbstractionsArchive", "Generated/Clock.g.cs", false)]
    [InlineData("Sample.Domain.abstractions", "Generated/Clock.g.cs", false)]
    public async Task Abstractions_Should_CheckCompiledFiles_When_TheirNamespaceContainsTheSegment(
        string typeNamespace, string path, bool expected)
    {
        var compilation = CreateLocationCompilation($"namespace {typeNamespace}; public sealed class Clock;", path);

        var diagnostics = await AnalyzeAbstractionsAsync(compilation);

        Assert.Equal(expected ? 1 : 0, diagnostics.Length);
    }

    [Theory(DisplayName = "A mixed partial concrete type is reported once on the authored part")]
    [InlineData("Generated/Clock.g.cs")]
    [InlineData("Abstractions/Clock.g.cs")]
    public async Task Abstractions_Should_ReportOnceOnAuthoredSource_When_AConcreteTypeHasAGeneratedPart(string generatedPath)
    {
        const string source = AbstractionsNamespace + "\npublic sealed partial class Clock;";
        var compilation = AddLocationSource(CreateLocationCompilation(source, generatedPath), source, "Abstractions/Clock.cs");

        var diagnostic = Assert.Single(await AnalyzeAbstractionsAsync(compilation));

        Assert.EndsWith("/Abstractions/Clock.cs", diagnostic.Location.SourceTree!.FilePath, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Compiled abstraction checks need only a Domain assembly and a matching namespace")]
    [InlineData(DomainAssembly, true)]
    [InlineData("Sample.Application", false)]
    public async Task Abstractions_Should_CheckDomainTypes_When_NoProjectDirectoryIsAvailable(string assembly, bool expected)
    {
        const string source = AbstractionsNamespace + "\npublic sealed class Clock;";
        var compilation = Generate(CreateCompilation("", assembly), source);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(expected ? [AbstractionLocationRule] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }
}
