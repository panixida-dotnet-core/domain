using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using PANiXiDA.Core.Domain.Generators.State;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Fact(DisplayName = "Incomplete expressions do not crash the analyzer while an entity is being edited")]
    public async Task Analyze_Should_IgnoreUnresolvedDeconstruction_When_CodeDoesNotCompile()
    {
        var compilation = CreateCompilation("""
            public sealed class Model : IEntity
            {
                public IReadOnlyCollection<Id>? Items { get; private set; }
                public void Update() { (Items, _) = new object(); }
                public object Get() => Unknown;
                public object BrokenInitializer() => new Holder<object> { Unknown = { 0 } };
                public object BrokenCollectionInitializer() => new ReadOnlyCollection<object>(new List<object> { { 0, 1 } });
                public object Handler() => M;
                private static void M() { }
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Contains(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        Assert.Empty(diagnostics);
    }

    [Theory(DisplayName = "Incomplete expressions do not crash collection analysis")]
    [InlineData("((object[])[new List<Id>()])[]")]
    [InlineData("(new ValueTuple<object, int>(new List<Id>(), 1) { Unknown = 1 }).Item1")]
    [InlineData("unknown with { }")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, _ => { return; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); (_, pair.Item2) = new object(); return pair; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); ((_, pair.Item2), _) = (new object(), 0); return pair; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); dynamic payload = new object(); (_, pair.Item2) = payload; return pair; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); (_, pair.Item2, _) = new ValueTuple<int, int>(0, 1); return pair; }).ToImmutableArray()")]
    public async Task Analyze_Should_HandleIncompleteExpressions_When_CodeDoesNotCompile(string expression)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                public object Get() => {{expression}};
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Contains(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
    }

    [Fact(DisplayName = "An unresolved positional base constructor does not crash collection analysis")]
    public async Task Analyze_Should_HandleUnresolvedPositionalBaseConstructor_When_CodeDoesNotCompile()
    {
        var compilation = CreateCompilation("""
            public record BaseBox(object Value);
            public sealed record DerivedBox(object Value) : BaseBox(Value, 1);

            public sealed class Model : IEntity
            {
                public DerivedBox Get() => new(new List<Id>());
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Contains(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
    }
}
