using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;
using PANiXiDA.Core.Domain.CodeFixes.Architecture;
using PANiXiDA.Core.Domain.CodeFixes.Architecture.Types;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
    private static async Task AssertSafeArchitectureFixAsync(string rule, string source, string expected)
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

    private static async Task AssertUnsafeArchitectureFixAsync(string rule, string source)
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

    private static CodeFixProvider GetDomainConventionProvider(string id) => id switch
    {
        "PDOMAIN020" => new ReadonlyFieldCodeFixProvider(),
        "PDOMAIN021" => new PrivateConstructorCodeFixProvider(),
        _ => new SealClassCodeFixProvider()
    };

    private sealed class ArchitectureDiagnostics : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken);
            return (await AnalyzeProjectAsync(document.Project, cancellationToken)).Where(diagnostic => diagnostic.Location.SourceTree == tree);
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>([]);

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            AnalyzeProjectAsync(project, cancellationToken);

        internal static async Task<IEnumerable<Diagnostic>> AnalyzeProjectAsync(Project project, CancellationToken cancellationToken)
        {
            var compilation = (await project.GetCompilationAsync(cancellationToken))!;
            var diagnostics = await compilation.WithAnalyzers([new DomainArchitectureAnalyzer(), new DomainProjectConventionAnalyzer()], project.AnalyzerOptions)
                .GetAnalyzerDiagnosticsAsync(cancellationToken);
            Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
            return diagnostics;
        }
    }
}
