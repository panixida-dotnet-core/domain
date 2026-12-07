using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.CodeFixes.Architecture.Types;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
    private const string EntityImport = "using PANiXiDA.Core.Domain.Entities; ";
    private const string UnsealedSource = "internal partial class Sample;";
    private const string ExplicitConstructorSource = EntityImport + """
        internal sealed class Sample : IEntity
        {
            public Sample(int value) => Value = value;
            public int Value { get; }
            public static Sample Create() => new(42);
        }
        """;

    [Theory(DisplayName = "Safe type fixes preserve declarations and leave a clean rerun")]
    [InlineData("PDOMAIN018", UnsealedSource, "internal sealed partial class Sample")]
    [InlineData("PDOMAIN018", "file class Sample;", "file sealed class Sample")]
    [InlineData("PDOMAIN018", "internal class Sample { public override string ToString() => string.Empty; }", "internal sealed class Sample")]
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
    public Task TypeFix_Should_PreserveDeclarations_When_TheEditIsSafe(string rule, string source, string expected) =>
        AssertSafeArchitectureFixAsync(rule, source, expected);

    [Theory(DisplayName = "Type fixes skip changes that could alter existing behavior")]
    [InlineData("PDOMAIN018", "public class Sample;")]
    [InlineData("PDOMAIN018", "internal class Sample; internal sealed class Derived : Sample;")]
    [InlineData("PDOMAIN018", "internal class Sample { protected void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "internal class Sample { private protected void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "internal class Sample { protected internal void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "internal class Sample { public virtual void OnCreated() { } }")]
    [InlineData("PDOMAIN018", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend\")] internal class Sample;")]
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
    public Task TypeFix_Should_SkipUnsafeEdits_When_ConstructionOrInheritanceWouldChange(string rule, string source) =>
        AssertUnsafeArchitectureFixAsync(rule, source);

    [Theory(DisplayName = "Domain code fixes do not edit generated declarations")]
    [InlineData("PDOMAIN018", UnsealedSource)]
    [InlineData("PDOMAIN020", "internal static class Sample { private static int _count; }")]
    [InlineData("PDOMAIN021", ExplicitConstructorSource)]
    public Task DomainFix_Should_SkipEdits_When_TheDeclarationIsGenerated(string rule, string source) =>
        AssertUnsafeArchitectureFixAsync(rule, "// <auto-generated />\n" + source);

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
}
