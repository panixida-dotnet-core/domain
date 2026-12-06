using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.CodeFixes.Declarations;

/// <summary>
/// Adds the partial modifiers required by domain source generators.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PartialDeclarationCodeFixProvider)), Shared]
public sealed partial class PartialDeclarationCodeFixProvider : CodeFixProvider
{
    private const string Title = "Add required partial modifiers";
    private static readonly FixAllProvider FixAll = new PartialFixAllProvider();

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
        [DomainDiagnosticIds.EnumerationPartialRequired, DomainDiagnosticIds.ValueObjectPartialRequired, DomainDiagnosticIds.StronglyTypedIdPartialRequired];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => FixAll;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var cancellationToken = context.CancellationToken;
        var model = (await context.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        var solution = context.Document.Project.Solution;

        foreach (var diagnostics in context.Diagnostics.GroupBy(diagnostic => diagnostic.Location.SourceSpan))
        {
            if (FindEdits(context.Document.Project, model, root, diagnostics.First(), cancellationToken) is { Count: > 0 } edits)
            {
                context.RegisterCodeFix(CodeAction.Create(Title, ct => ApplyAsync(solution, edits, ct), Title), [.. diagnostics]);
            }
        }
    }

    private static Dictionary<DocumentId, HashSet<TextSpan>>? FindEdits(Project project, SemanticModel model, SyntaxNode root,
        Diagnostic diagnostic, CancellationToken cancellationToken)
    {
        var span = diagnostic.Location.SourceSpan;
        return root.FindToken(span.Start).Parent is TypeDeclarationSyntax declaration && declaration.Identifier.Span == span
            ? FindDeclarationEdits(project, model, declaration, cancellationToken) : null;
    }

    private static Dictionary<DocumentId, HashSet<TextSpan>>? FindDeclarationEdits(Project project, SemanticModel model,
        TypeDeclarationSyntax declaration, CancellationToken cancellationToken)
    {
        var edits = new Dictionary<DocumentId, HashSet<TextSpan>>();
        for (var type = model.GetDeclaredSymbol(declaration, cancellationToken); type is not null; type = type.ContainingType)
        {
            var parts = type.DeclaringSyntaxReferences.Select(reference => (TypeDeclarationSyntax)reference.GetSyntax(cancellationToken)).ToArray();
            if (parts.Any(part => part.Modifiers.Any(SyntaxKind.FileKeyword)) || (parts.Length > 1 && !parts.Any(IsPartial)))
            {
                return null;
            }

            foreach (var part in parts.Where(part => !IsPartial(part)))
            {
                var documentId = project.Solution.GetDocumentId(part.SyntaxTree, project.Id);
                if (!project.Solution.ContainsDocument(documentId))
                {
                    return null;
                }

                AddEdits(edits, documentId, [part.Span]);
            }
        }

        return edits;
    }

    private static bool IsPartial(TypeDeclarationSyntax declaration) => declaration.Modifiers.Any(SyntaxKind.PartialKeyword);

    private static void AddEdits(Dictionary<DocumentId, HashSet<TextSpan>> edits, DocumentId documentId, IEnumerable<TextSpan> spans)
    {
        if (!edits.TryGetValue(documentId, out var declarations))
        {
            declarations = [];
            edits.Add(documentId, declarations);
        }

        declarations.UnionWith(spans);
    }

    private static async Task<Solution> ApplyAsync(Solution solution, Dictionary<DocumentId, HashSet<TextSpan>> edits,
        CancellationToken cancellationToken)
    {
        foreach (var edit in edits)
        {
            var root = (await solution.GetDocument(edit.Key)!.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var targets = edit.Value.Select(span => root.FindNode(span, getInnermostNodeForTie: true));
            solution = solution.WithDocumentSyntaxRoot(edit.Key, root.ReplaceNodes(targets, (_, updated) => AddPartial((TypeDeclarationSyntax)updated)));
        }

        return solution;
    }

    private static TypeDeclarationSyntax AddPartial(TypeDeclarationSyntax declaration)
    {
        return declaration.WithoutLeadingTrivia()
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PartialKeyword).WithTrailingTrivia(SyntaxFactory.Space))
            .WithLeadingTrivia(declaration.GetLeadingTrivia());
    }
}
