using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;

namespace PANiXiDA.Core.Domain.CodeFixes.Declarations;

public sealed partial class PartialDeclarationCodeFixProvider : CodeFixProvider
{
    private sealed class PartialFixAllProvider : FixAllProvider
    {
        public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() =>
            [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution];

        public override Task<CodeAction?> GetFixAsync(FixAllContext fixAllContext) =>
            Task.FromResult<CodeAction?>(CodeAction.Create(Title, ct => FixAsync(fixAllContext, ct), Title));

        private static async Task<Solution> FixAsync(FixAllContext context, CancellationToken cancellationToken)
        {
            var edits = new Dictionary<DocumentId, HashSet<TextSpan>>();
            if (context.Scope == FixAllScope.Document)
            {
                var document = context.Document!;
                var diagnostics = await context.GetDocumentDiagnosticsAsync(document).ConfigureAwait(false);
                await CollectEditsAsync(document, diagnostics, edits, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var projects = context.Scope == FixAllScope.Solution ? context.Solution.Projects : [context.Project];
                foreach (var project in projects)
                {
                    await CollectProjectEditsAsync(context, project, edits, cancellationToken).ConfigureAwait(false);
                }
            }

            return await ApplyAsync(context.Solution, edits, cancellationToken).ConfigureAwait(false);
        }

        private static async Task CollectProjectEditsAsync(FixAllContext context, Project project,
            Dictionary<DocumentId, HashSet<TextSpan>> edits, CancellationToken cancellationToken)
        {
            var diagnostics = await context.GetAllDiagnosticsAsync(project).ConfigureAwait(false);
            foreach (var group in diagnostics.GroupBy(diagnostic => project.Solution.GetDocumentId(diagnostic.Location.SourceTree, project.Id)))
            {
                if (project.Solution.GetDocument(group.Key) is { } document)
                {
                    await CollectEditsAsync(document, group, edits, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private static async Task CollectEditsAsync(Document document, IEnumerable<Diagnostic> diagnostics,
            Dictionary<DocumentId, HashSet<TextSpan>> edits, CancellationToken cancellationToken)
        {
            var model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
            var root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
            foreach (var diagnostic in diagnostics)
            {
                if (FindEdits(document.Project, model, root, diagnostic, cancellationToken) is { } matches)
                {
                    foreach (var match in matches)
                    {
                        AddEdits(edits, match.Key, match.Value);
                    }
                }
            }
        }
    }
}
