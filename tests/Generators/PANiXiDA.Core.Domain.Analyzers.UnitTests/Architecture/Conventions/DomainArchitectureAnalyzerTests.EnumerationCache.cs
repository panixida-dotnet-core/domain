using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string EnumerationCacheMarker =
        "[System.CodeDom.Compiler.GeneratedCode(\"PANiXiDA.Core.Domain.SourceGenerators.Enumerations.EnumerationGenerator\", \"1.0\")]";

    [Theory(DisplayName = "Only the built-in enumeration generator's cache is exempt from static state checks")]
    [InlineData("", false)]
    [InlineData("private static readonly Lazy<int> Cache = new(static () => 1);", true)]
    [InlineData("[Obsolete] private static readonly Lazy<int> Cache = new(static () => 1);", true)]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"Other\", \"1\")] private static readonly Lazy<int> Cache = new(static () => 1);", true)]
    [InlineData(EnumerationCacheMarker + " private static readonly Lazy<int> Cache = new(static () => 1);", true)]
    public async Task StaticState_Should_CheckDomainStateAndIgnoreEnumerationCache_When_TheBuiltInGeneratorRuns(string member, bool expected)
    {
        var source = $$"""
            public sealed partial class Status : Enumeration<Status>
            {
                public static readonly Status Open = new(1, nameof(Open));
                private Status(int id, string name) : base(id, name) { }
                {{member}}
            }
            """;
        var compilation = CreateCompilation(Imports + "\n" + source, DomainAssembly);

        var diagnostics = await AnalyzeAsync(RunGenerator(compilation, new EnumerationGenerator()));

        if (expected)
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal(StaticStateRule, issue.Id);
            Assert.Contains("Status.Cache", issue.GetMessage(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Theory(DisplayName = "The built-in enumeration cache remains valid when either generated name collides")]
    [InlineData("private const int __enumerationValues = 1;", "__enumerationValues_", "EnumerationValues")]
    [InlineData("private sealed class EnumerationValues;", "__enumerationValues", "EnumerationValues_")]
    [InlineData("private const int __enumerationValues = 1, __enumerationValues_ = 2; "
        + "private sealed class EnumerationValues; private sealed class EnumerationValues_;", "__enumerationValues__", "EnumerationValues__")]
    public async Task StaticState_Should_AcceptGeneratedCache_When_EnumerationNamesCollide(string member, string fieldName, string holderName)
    {
        var source = $$"""
            public sealed partial class Status : Enumeration<Status>
            {
                public static readonly Status Open = new(1, nameof(Open));
                private Status(int id, string name) : base(id, name) { }
                {{member}}
            }
            """;
        var compilation = RunGenerator(CreateCompilation(Imports + "\n" + source, DomainAssembly), new EnumerationGenerator());
        var cache = Assert.IsType<IFieldSymbol>(Assert.Single(compilation.GetTypeByMetadataName("Status")!.GetMembers(fieldName)), exactMatch: false);
        var lazy = Assert.IsType<INamedTypeSymbol>(cache.Type, exactMatch: false);

        Assert.Equal(holderName, Assert.Single(lazy.TypeArguments).Name);
        Assert.Empty(await AnalyzeAsync(compilation));
    }

    [Theory(DisplayName = "An attributed enumeration field must match the generated cache structure")]
    [InlineData("__enumerationValuesOther", "EnumerationValues", "private sealed class EnumerationValues;", true)]
    [InlineData("__enumerationValues", "T", "private sealed class EnumerationValues;", true)]
    [InlineData("__enumerationValues", "EnumerationValues", "private struct EnumerationValues;", true)]
    [InlineData("__enumerationValues", "EnumerationValues", "private class EnumerationValues;", true)]
    [InlineData("__enumerationValues", "EnumerationValues", "public sealed class EnumerationValues;", true)]
    [InlineData("__enumerationValues", "OtherValues", "private sealed class OtherValues;", true)]
    [InlineData("__enumerationValues", "Outer.EnumerationValues", "private sealed class EnumerationValues;", true)]
    [InlineData("__enumerationValues", "EnumerationValues", "private sealed class EnumerationValues { public IReadOnlyList<Status<T>> All => []; }", false)]
    [InlineData("__enumerationValues", "EnumerationValues", "private sealed class EnumerationValues;", true)]
    public async Task StaticState_Should_Report_When_AttributedEnumerationFieldIsNotTheLookupCache(
        string fieldName, string argument, string holder, bool generated)
    {
        var lookup = generated ? "[]" : "__enumerationValues.Value.All";
        var source = Imports + "\n" + $$"""
            public static partial class Outer
            {
                private sealed class EnumerationValues;

                public sealed partial class Status<T> : Enumeration<Status<T>>
                {
                    private Status() : base(1, "Open") { }
                    {{EnumerationCacheMarker}}
                    private static readonly Lazy<{{argument}}> {{fieldName}} = new(static () => default!);
                    public static IReadOnlyList<Status<T>> GetAll() => {{lookup}};
                    {{holder}}
                }
            }
            """;
        var compilation = CreateCompilation("""
            public static partial class Outer
            {
                public sealed partial class Status<T>
                {
                    public static int GetAll(int value) => value;
                }
            }
            """, DomainAssembly);
        compilation = generated ? Generate(compilation, source) : compilation.AddSyntaxTrees(
            CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken));

        var diagnostics = await AnalyzeAsync(compilation);

        var issue = Assert.Single(diagnostics, diagnostic => diagnostic.Id == StaticStateRule);
        Assert.Contains($"Status<T>.{fieldName}", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "The lookup holder must be declared alongside the marked field")]
    public async Task StaticState_Should_Report_When_LookupHolderBelongsToAnotherFile()
    {
        var authored = Imports + "\n" + """
            public sealed partial class Status : Enumeration<Status>
            {
                private Status() : base(1, "Open") { }
                private sealed class EnumerationValues { public IReadOnlyList<Status> All => []; }
            }
            """;
        var generated = Imports + "\n" + $$"""
            public sealed partial class Status
            {
                {{EnumerationCacheMarker}}
                private static readonly Lazy<EnumerationValues> __enumerationValues = new(static () => new());
                public static IReadOnlyList<Status> GetAll() => __enumerationValues.Value.All;
            }
            """;

        var diagnostics = await AnalyzeAsync(Generate(CreateCompilation(authored, DomainAssembly), generated));

        Assert.Equal(StaticStateRule, Assert.Single(diagnostics).Id);
    }
}
