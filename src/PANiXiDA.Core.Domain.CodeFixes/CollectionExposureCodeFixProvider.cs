using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.CodeFixes;

/// <summary>
/// Wraps a directly returned list in a read-only view when the return contract supports it.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(CollectionExposureCodeFixProvider)), Shared]
public sealed class CollectionExposureCodeFixProvider : CodeFixProvider
{
    private const string Title = "Return a read-only collection view";
    private const string AsReadOnly = nameof(List<object>.AsReadOnly);

    private static readonly FixAllProvider FixAll = FixAllProvider.Create(
        (context, document, diagnostics) => FixDocumentAsync(document, diagnostics, context.CancellationToken),
        [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution]);

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => ["PDOMAIN005"];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => FixAll;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        // C# documents support semantic models. Use the tree from the same model for both binding and editing.
        var model = (await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(context.CancellationToken).ConfigureAwait(false);

        foreach (var diagnostic in context.Diagnostics)
        {
            if (FindReturnReplacement(root, model, diagnostic, context.CancellationToken) is { } edit)
            {
                context.RegisterCodeFix(CodeAction.Create(Title, _ =>
                    Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(edit.Expression, edit.Replacement))),
                    AsReadOnly), diagnostic);
            }
        }
    }

    private static async Task<Document?> FixDocumentAsync(
        Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var model = (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);

        var replacements = new Dictionary<ExpressionSyntax, ExpressionSyntax>();
        foreach (var diagnostic in diagnostics)
        {
            if (FindReturnReplacement(root, model, diagnostic, cancellationToken) is { } edit)
            {
                replacements[edit.Expression] = edit.Replacement;
            }
        }

        return replacements.Count == 0
            ? null
            : document.WithSyntaxRoot(root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]));
    }

    private static (ExpressionSyntax Expression, ExpressionSyntax Replacement)? FindReturnReplacement(
        SyntaxNode root, SemanticModel model, Diagnostic diagnostic, CancellationToken cancellationToken)
    {
        if (!diagnostic.Properties.ContainsKey(AsReadOnly)
            || root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true) is not ExpressionSyntax expression)
        {
            return null;
        }

        while (expression.Parent is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized;
        }

        if (expression.Parent is not (ArrowExpressionClauseSyntax or ReturnStatementSyntax))
        {
            return null;
        }

        var type = model.GetTypeInfo(expression, cancellationToken);
        var target = type.ConvertedType!;
        if ((model.GetNullableContext(expression.SpanStart) & NullableContext.Enabled) != NullableContext.Enabled
            || type.Nullability.FlowState != NullableFlowState.NotNull
            || target.TypeKind != TypeKind.Interface)
        {
            return null;
        }

        var invocation = SyntaxFactory.InvocationExpression(SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression, expression.WithoutTrivia(), SyntaxFactory.IdentifierName(AsReadOnly)));
        var method = model.GetSpeculativeSymbolInfo(expression.SpanStart, invocation, SpeculativeBindingOption.BindAsExpression).Symbol;
        if (method is not IMethodSymbol { ReturnType: INamedTypeSymbol view }
            || !SymbolEqualityComparer.Default.Equals(view.OriginalDefinition,
                model.Compilation.GetTypeByMetadataName("System.Collections.ObjectModel.ReadOnlyCollection`1"))
            || !model.Compilation.ClassifyConversion(view, target).IsImplicit
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition,
                model.Compilation.GetTypeByMetadataName("System.Collections.Generic.List`1")))
        {
            return null;
        }

        // Flow analysis can treat a reference from an oblivious declaration as non-null.
        var declarationAnnotation = model.GetSymbolInfo(expression, cancellationToken).Symbol switch
        {
            IFieldSymbol field => field.NullableAnnotation,
            ILocalSymbol local => local.NullableAnnotation,
            IParameterSymbol parameter => parameter.NullableAnnotation,
            _ => NullableAnnotation.None
        };
        if (declarationAnnotation == NullableAnnotation.None)
        {
            return null;
        }

        return (expression, invocation.WithTriviaFrom(expression));
    }
}
