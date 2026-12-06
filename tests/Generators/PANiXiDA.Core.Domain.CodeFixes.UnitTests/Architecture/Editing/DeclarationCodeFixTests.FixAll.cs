using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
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
}
