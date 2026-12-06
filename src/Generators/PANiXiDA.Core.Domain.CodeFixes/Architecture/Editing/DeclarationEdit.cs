using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture.Editing;

internal sealed class DeclarationEdit(SyntaxNode declaration, Func<SyntaxNode, SyntaxNode> replace)
{
    private SyntaxNode Declaration { get; } = declaration;

    private Func<SyntaxNode, SyntaxNode> Replace { get; } = replace;

    internal delegate Task<DeclarationEdit?> FindEdit(Document document, SemanticModel model, SyntaxNode root,
        Diagnostic diagnostic, CancellationToken cancellationToken);

    internal static FixAllProvider CreateFixAll(FindEdit findEdit) =>
        FixAllProvider.Create((context, document, diagnostics) => FixDocumentAsync(document, diagnostics, findEdit, context.CancellationToken),
            [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution]);

    internal static async Task RegisterFixesAsync(CodeFixContext context, string title, FindEdit findEdit)
    {
        var token = context.CancellationToken;
        var model = (await context.Document.GetSemanticModelAsync(token).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(token).ConfigureAwait(false);
        foreach (var diagnostic in context.Diagnostics)
        {
            var edit = await FindCompiledEditAsync(context.Document, model, root, diagnostic, findEdit, token).ConfigureAwait(false);
            context.RegisterCodeFixFromCandidate(title, edit?.Document, diagnostic);
        }
    }

    private static async Task<Document?> FixDocumentAsync(Document document, ImmutableArray<Diagnostic> diagnostics,
        FindEdit findEdit, CancellationToken token)
    {
        var model = (await document.GetSemanticModelAsync(token).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(token).ConfigureAwait(false);
        var replacements = new Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>();
        foreach (var diagnostic in diagnostics)
        {
            if (await FindCompiledEditAsync(document, model, root, diagnostic, findEdit, token).ConfigureAwait(false) is { } result)
            {
                replacements[result.Edit.Declaration] = result.Edit.Replace;
            }
        }

        return replacements.Count == 0 ? null : await CompiledDeclarationEdit.TryCreateAsync(document,
            root.ReplaceNodes(replacements.Keys, (original, rewritten) => replacements[original](rewritten)), token).ConfigureAwait(false);
    }

    private static async Task<(DeclarationEdit Edit, Document Document)?> FindCompiledEditAsync(Document document, SemanticModel model,
        SyntaxNode root, Diagnostic diagnostic, FindEdit findEdit, CancellationToken token)
    {
        if (await findEdit(document, model, root, diagnostic, token).ConfigureAwait(false) is not { } edit)
        {
            return null;
        }

        var updated = await CompiledDeclarationEdit.TryCreateAsync(document,
            root.ReplaceNode(edit.Declaration, edit.Replace(edit.Declaration)), token).ConfigureAwait(false);
        return updated is null ? null : (edit, updated);
    }
}
