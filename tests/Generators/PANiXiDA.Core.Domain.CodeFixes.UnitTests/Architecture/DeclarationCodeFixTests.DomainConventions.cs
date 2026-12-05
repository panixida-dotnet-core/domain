using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.CodeFixes.Architecture;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
    private const string EntityImport = "using PANiXiDA.Core.Domain.Entities; ";
    private const string UnsealedSource = "internal partial class Sample;";
    private const string StaticFieldSource = "internal static class Sample { private static int _value = 1; public static int Get() => _value; }";
    private const string ExplicitConstructorSource = EntityImport + """
        internal sealed class Sample : IEntity
        {
            public Sample(int value) => Value = value;
            public int Value { get; }
            public static Sample Create() => new(42);
        }
        """;

    [Theory(DisplayName = "Domain convention fixes preserve declarations and leave a clean rerun")]
    [InlineData("PDOMAIN018", UnsealedSource, "internal sealed partial class Sample")]
    [InlineData("PDOMAIN018", "file class Sample;", "file sealed class Sample")]
    [InlineData("PDOMAIN018", "internal class Sample { public override string ToString() => string.Empty; }", "internal sealed class Sample")]
    [InlineData("PDOMAIN020", StaticFieldSource, "private static readonly int _value")]
    [InlineData("PDOMAIN020", StaticFieldSource + " internal static class Consumer { public static int Read() => Sample.Get(); }",
        "private static readonly int _value")]
    [InlineData("PDOMAIN020", "internal static class Sample { private static int _value; static Sample() => _value = 1; }",
        "private static readonly int _value")]
    [InlineData("PDOMAIN021", ExplicitConstructorSource, "private Sample(int value) => Value = value;")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } " +
        "private Sample(int value) { } public static Sample Create() => new Sample(); " +
        "public static System.Collections.Generic.List<Sample> CreateMany() => [new Sample()]; " +
        "private sealed class Nested { public Sample Copy() => new Sample(); } }", "private Sample()")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public static Sample Create() => new(); }",
        "private Sample()")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample() : IEntity { public static Sample Create() => new(); }",
        "private Sample()")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample(\n) : IEntity { public static Sample Create() => new(); }",
        "private Sample()")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed partial class Sample() { public static Sample Create() => new(); } " +
        "internal sealed partial class Sample : IEntity;", "private Sample()")]
    [InlineData("PDOMAIN009", "using PANiXiDA.Core.Domain.DomainEvents; internal record Sample : DomainEvent;", "internal sealed record Sample")]
    [InlineData("PDOMAIN007", "using PANiXiDA.Core.Domain.ValueObjects; internal class Sample : ValueObject { private Sample() { } " +
        "protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => []; }", "internal sealed class Sample")]
    public async Task DomainConventionFix_Should_PreserveConstructionAndState_When_TheEditIsSafe(string rule, string source, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Sample.Domain").AddDocument("Sample.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token), item => item.Id == rule);

        var action = Assert.Single(await GetActionsAsync(GetDomainConventionProvider(rule), document, diagnostic, token));
        Assert.False(string.IsNullOrWhiteSpace(action.EquivalenceKey));
        var changed = (await ApplyAsync(action, token)).GetDocument(document.Id)!;

        Assert.Contains(expected, (await changed.GetTextAsync(token)).ToString(), StringComparison.Ordinal);
        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(changed.Project, token));
    }

    [Theory(DisplayName = "Domain convention fixes skip changes that could alter existing behavior")]
    [InlineData("PDOMAIN018", "public class Sample;")]
    [InlineData("PDOMAIN018", "internal class Sample; internal sealed class Derived : Sample;")]
    [InlineData("PDOMAIN018", "internal class Sample { protected void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "internal class Sample { private protected void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "internal class Sample { protected internal void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "internal class Sample { public virtual void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend\")] internal class Sample;")]
    [InlineData("PDOMAIN020", "internal static class Sample { public static int Value = 1; }")]
    [InlineData("PDOMAIN020", "internal static class Sample { private static int _value; public static void Reset() => _value = 0; }")]
    [InlineData("PDOMAIN020", "internal static class Sample { private static int _value = 1; public static int Read() => _value; " +
        "public static void Reset() => typeof(Sample).GetField(nameof(_value), System.Reflection.BindingFlags.Static | " +
        "System.Reflection.BindingFlags.NonPublic)!.SetValue(null, 0); }")]
    [InlineData("PDOMAIN020", "internal static class Sample { private static int[] _items = []; }")]
    [InlineData("PDOMAIN020", "internal static class Sample { public static int Value { get; private set; } }")]
    [InlineData("PDOMAIN021", EntityImport + "public sealed class Sample : IEntity { public Sample() { } public static Sample Create() => new(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } public object Copy() => new Sample(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } public static object Create() => new Sample(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } public static Sample Value => new Sample(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } " +
        "private sealed class Nested { public static Sample Create() => new Sample(); } }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed partial class Sample : IEntity;")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed record Sample() : IEntity { public static Sample Create() => new(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal class Base; internal sealed class Sample() : Base(), IEntity { public static Sample Create() => new(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample(int value) : IEntity { public int Value => value; public static Sample Create() => new(1); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample(/* keep */) : IEntity { public static Sample Create() => new(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { [System.Obsolete] public Sample() { } public static Sample Create() => new(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { internal Sample() { } public static Sample Create() => new(); } " +
        "internal static class Consumer { public static Sample Create() => new(); }")]
    [InlineData("PDOMAIN021", ExplicitConstructorSource + " internal static class Consumer { public static object? Create() => System.Activator.CreateInstance(typeof(Sample), 42); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } public static Sample Create() => new(); } " +
        "internal static class Consumer { public static Sample Create() => System.Activator.CreateInstance<Sample>(); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } public static Sample Create() => new(); } " +
        "internal static class Consumer { public static Sample Create() => new System.Lazy<Sample>().Value; }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample() { } public static Sample Create() => new(); } " +
        "internal static class Consumer { public static System.Lazy<Sample> Deferred() => new(); }")]
    [InlineData("PDOMAIN021", ExplicitConstructorSource + " internal static class Consumer { public static Sample Create(dynamic value) => new Sample(value); }")]
    [InlineData("PDOMAIN021", ExplicitConstructorSource + " internal static class Consumer { public static Sample Create(dynamic value) => new(value); }")]
    [InlineData("PDOMAIN021", EntityImport + "internal sealed class Sample : IEntity { public Sample(string s) { } " +
        "public Sample(System.Uri uri) { } public static Sample Create() => new Sample(\"valid\"); " +
        "public static Sample Ambiguous() => new Sample(null); }")]
    public async Task DomainConventionFix_Should_SkipUnsafeEdits_When_ConstructionOrStateWouldChange(string rule, string source)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Sample.Domain").AddDocument("Sample.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostics = (await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token)).Where(item => item.Id == rule).ToArray();

        Assert.NotEmpty(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Assert.Empty(await GetActionsAsync(GetDomainConventionProvider(rule), document, diagnostic, token));
        }
    }

    [Theory(DisplayName = "Constructor fixes require the exact constructor or type identifier span")]
    [InlineData(ExplicitConstructorSource, false)]
    [InlineData(ExplicitConstructorSource, true)]
    [InlineData(EntityImport + "internal sealed class Sample : IEntity { public static Sample Create() => new(); }", false)]
    public async Task ConstructorFix_Should_RequireAMatchingIdentifier_When_DiagnosticSpanIsStale(string source, bool outside)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Sample.Domain").AddDocument("Sample.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token));
        var span = outside ? new TextSpan(source.IndexOf("Value {", StringComparison.Ordinal), "Value".Length)
            : diagnostic.Location.SourceSpan;
        var changedLocation = Location.Create(diagnostic.Location.SourceTree!, new TextSpan(span.Start, span.Length - 1));
        var changedDiagnostic = Diagnostic.Create(diagnostic.Descriptor, changedLocation, "Sample");

        Assert.Empty(await GetActionsAsync(new PrivateConstructorCodeFixProvider(), document, changedDiagnostic, token));
    }

    [Theory(DisplayName = "Domain convention Fix All works across projects and is idempotent")]
    [InlineData("PDOMAIN018", UnsealedSource)]
    [InlineData("PDOMAIN020", StaticFieldSource)]
    [InlineData("PDOMAIN021", ExplicitConstructorSource)]
    public async Task DomainConventionFixAll_Should_UpdateAcrossSolution_When_SeveralProjectsContainSafeEdits(string rule, string source)
    {
        using var workspace = new AdhocWorkspace();
        var first = CreateProject(workspace, "First.Domain").AddDocument("First.cs", source);
        Assert.True(workspace.TryApplyChanges(first.Project.Solution));
        var second = CreateProject(workspace, "Second.Domain").AddDocument("Second.cs", source);
        var token = TestContext.Current.CancellationToken;

        var solution = await FixAllAsync(GetDomainConventionProvider(rule), second, token, diagnostics: new ArchitectureDiagnostics());

        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(solution.GetProject(first.Project.Id)!, token));
        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(solution.GetProject(second.Project.Id)!, token));
    }

    [Theory(DisplayName = "Fix All applies safe changes when the first diagnostic cannot be fixed")]
    [InlineData("PDOMAIN018", "public class PublicClass;", UnsealedSource, "internal sealed partial class Sample")]
    [InlineData("PDOMAIN020", "internal static class Mutable { public static int Value; }", StaticFieldSource,
        "private static readonly int _value")]
    [InlineData("PDOMAIN021", EntityImport + "public sealed class PublicConstructor : IEntity { public PublicConstructor() { } }",
        ExplicitConstructorSource, "private Sample(int value)")]
    public async Task DomainConventionFixAll_Should_ApplySafeFixes_When_TheFirstDiagnosticHasNoAction(string rule,
        string unsafeSource, string safeSource, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var unsafeDocument = CreateProject(workspace, "Sample.Domain").AddDocument("First.cs", unsafeSource);
        var safeDocument = unsafeDocument.Project.AddDocument("Second.cs", safeSource);
        var provider = GetDomainConventionProvider(rule);
        var token = TestContext.Current.CancellationToken;
        var context = new FixAllContext(safeDocument.Project.GetDocument(unsafeDocument.Id)!, provider, FixAllScope.Solution,
            codeActionEquivalenceKey: null, [rule], new ArchitectureDiagnostics(), token);

        var action = await provider.GetFixAllProvider()!.GetFixAsync(context);
        Assert.NotNull(action);
        var updated = await ApplyAsync(action, token);

        Assert.Equal(unsafeSource, (await updated.GetDocument(unsafeDocument.Id)!.GetTextAsync(token)).ToString());
        Assert.Contains(expected, (await updated.GetDocument(safeDocument.Id)!.GetTextAsync(token)).ToString(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Document Fix All preserves both the containing class and nested class edits")]
    public async Task SealClassFixAll_Should_PreserveNestedEdits_When_ContainerAndNestedClassBothNeedSealing()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Sample.Domain").AddDocument("Sample.cs",
            "internal class Container { private class Nested; }");
        var token = TestContext.Current.CancellationToken;

        var solution = await FixAllAsync(new SealClassCodeFixProvider(), document, token,
            FixAllScope.Document, new ArchitectureDiagnostics());

        var updated = solution.GetDocument(document.Id)!;
        var text = (await updated.GetTextAsync(token)).ToString();
        Assert.Contains("internal sealed class Container", text, StringComparison.Ordinal);
        Assert.Contains("private sealed class Nested", text, StringComparison.Ordinal);
        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(updated.Project, token));
    }

    private static CodeFixProvider GetDomainConventionProvider(string id) => id switch
    {
        "PDOMAIN020" => new ReadonlyFieldCodeFixProvider(),
        "PDOMAIN021" => new PrivateConstructorCodeFixProvider(),
        _ => new SealClassCodeFixProvider()
    };
}
