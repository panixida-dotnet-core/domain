using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Domain conventions analyze declarations introduced by a source generator")]
    [InlineData(DomainAssembly, true, "public WithConstructor() { }")]
    [InlineData(DomainAssembly, true, "")]
    [InlineData("Sample.Application", false, "public WithConstructor() { }")]
    public async Task DomainConventions_Should_ReportOnlyDomainRules_When_SourceGeneratorAddsViolations(
        string assembly, bool expected, string constructor)
    {
        var source = $$"""
            public record UnsealedEvent : DomainEvent;
            public sealed record NonScalarEvent : DomainEvent
            {
                private readonly int[] _payload = [];
            }
            public static class State { public static int Count; }
            public sealed class WithConstructor : IEntity { {{constructor}} }
            public sealed class Identifier : IStronglyTypedId
            {
                public Identifier() { }
                public Guid Value => Guid.Empty;
            }
            """;

        var diagnostics = await AnalyzeAsync(Generate(CreateCompilation("", assembly), Imports + "\n" + source));

        Assert.Equal(expected ? [DomainClassRule, EventPayloadRule, StaticStateRule, DomainConstructorRule] : [],
            diagnostics.Select(diagnostic => diagnostic.Id).Order());
        Assert.All(diagnostics, diagnostic => Assert.EndsWith("ConventionOutput.cs", diagnostic.Location.SourceTree!.FilePath));
    }

    [Fact(DisplayName = "Generated domain declarations can be valid and complete authored partial types")]
    public async Task DomainConventions_Should_NotReport_When_GeneratedStateAndPartialTypesAreValid()
    {
        const string source = """
            public sealed partial record Event(Guid? CorrelationId) : DomainEvent;
            public sealed partial class Entity : IEntity { private Entity() { } }
            public static class Constants
            {
                public static ImmutableArray<int> Values { get; } = [1];
                public static readonly int Capacity = 10;
            }
            """;
        var compilation = CreateCompilation("public partial record Event; public partial class Entity;", DomainAssembly);

        Assert.Empty(await AnalyzeAsync(Generate(compilation, Imports + "\n" + source)));
    }

    [Fact(DisplayName = "Domain conventions find generated private inherited fields and static property backing fields")]
    public async Task DomainConventions_Should_ReportOnGeneratedMembers_When_FieldsAndPropertiesCarryState()
    {
        const string source = """
            public abstract record Parent<T> : DomainEvent { private readonly T _hidden = default!; }
            public sealed record Child : Parent<int[]>;
            public static partial class State { public static List<int> Values { get; } = []; }
            """;
        var compilation = CreateCompilation("public static partial class State;", DomainAssembly);

        var diagnostics = await AnalyzeAsync(Generate(compilation, Imports + "\n" + source));

        Assert.Collection(diagnostics.OrderBy(diagnostic => diagnostic.Id),
            diagnostic => Assert.Contains("_hidden", diagnostic.GetMessage(), StringComparison.Ordinal),
            diagnostic => Assert.Contains("State.Values", diagnostic.GetMessage(), StringComparison.Ordinal));
        Assert.Equal([EventPayloadRule, StaticStateRule], diagnostics.Select(diagnostic => diagnostic.Id).Order());
    }

    [Fact(DisplayName = "A generated-code attribute does not hide a domain convention violation")]
    public async Task DomainConventions_Should_Report_When_ATypeIsMarkedAsGenerated()
    {
        const string source = """
            [System.CodeDom.Compiler.GeneratedCode("Test", "1")]
            public class Unsealed
            {
                public static int Counter;
                public record NestedEvent : DomainEvent;
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source, DomainAssembly));

        Assert.Equal([DomainClassRule, DomainClassRule, StaticStateRule], diagnostics.Select(diagnostic => diagnostic.Id).Order());
    }

    [Fact(DisplayName = "An event cannot expose a scalar by reference")]
    public async Task EventPayload_Should_Report_When_GeneratedPropertyReturnsScalarByReference()
    {
        const string source = """
            public sealed record Event : DomainEvent
            {
                private static readonly int Value = 1;
                public ref readonly int Payload => ref Value;
            }
            """;

        var diagnostics = await AnalyzeAsync(Generate(CreateCompilation("", DomainAssembly), Imports + "\n" + source));

        Assert.Equal(EventPayloadRule, Assert.Single(diagnostics).Id);
        Assert.Contains("by-reference int", diagnostics[0].GetMessage(), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Only the built-in enumeration generator's cache is exempt from static state checks")]
    [InlineData("", false)]
    [InlineData("private static readonly Lazy<int> Cache = new(static () => 1);", true)]
    [InlineData("[Obsolete] private static readonly Lazy<int> Cache = new(static () => 1);", true)]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"Other\", \"1\")] private static readonly Lazy<int> Cache = new(static () => 1);", true)]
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

    private static CSharpCompilation Generate(CSharpCompilation compilation, string source) =>
        RunGenerator(compilation, new ConventionGenerator(source));

    private static CSharpCompilation RunGenerator(CSharpCompilation compilation, IIncrementalGenerator generator)
    {
        var driver = CSharpGeneratorDriver.Create(generator.AsSourceGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics, TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics);
        return (CSharpCompilation)updated;
    }

    private sealed class ConventionGenerator(string source) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterPostInitializationOutput(output => output.AddSource("ConventionOutput.cs", "// <auto-generated />\n" + source));
    }
}
