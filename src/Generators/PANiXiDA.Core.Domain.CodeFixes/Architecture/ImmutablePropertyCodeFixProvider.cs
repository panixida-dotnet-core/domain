using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

using PANiXiDA.Core.Domain.CodeFixes.Architecture.Editing;
using PANiXiDA.Core.Domain.CodeFixes.Architecture.Immutability;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture;

/// <summary>
/// Removes unused private writers from get-only domain value candidates.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ImmutablePropertyCodeFixProvider)), Shared]
public sealed class ImmutablePropertyCodeFixProvider : CodeFixProvider
{
    private const string Title = "Remove the private accessor";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
        [DomainDiagnosticIds.DomainValueProperty, DomainDiagnosticIds.IdentifierProperty];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var token = context.CancellationToken;
        var model = (await context.Document.GetSemanticModelAsync(token).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(token).ConfigureAwait(false);

        foreach (var diagnostic in context.Diagnostics)
        {
            if (FindPrivateWriter(root, model, diagnostic, token) is not { } accessor)
            {
                continue;
            }

            var property = accessor.FirstAncestorOrSelf<PropertyDeclarationSyntax>()!;
            var replacement = property.RemoveNode(accessor,
                SyntaxRemoveOptions.KeepExteriorTrivia | SyntaxRemoveOptions.KeepUnbalancedDirectives)!;
            context.RegisterCodeFixFromCandidate(Title, await CompiledDeclarationEdit.TryCreateAsync(context.Document,
                root.ReplaceNode(property, replacement.WithAdditionalAnnotations(Formatter.Annotation)), token).ConfigureAwait(false), diagnostic);
        }
    }

    private static AccessorDeclarationSyntax? FindPrivateWriter(SyntaxNode root, SemanticModel model, Diagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var span = diagnostic.Location.SourceSpan;
        if (root.FindToken(span.Start).Parent is not PropertyDeclarationSyntax
            {
                AttributeLists.Count: 0,
                AccessorList: { } accessors
            } property
            || property.Identifier.Span != span || property.Modifiers.Any(SyntaxKind.PartialKeyword)
            || accessors.Accessors.Any(accessor => accessor.Body is not null || accessor.ExpressionBody is not null
                || accessor.AttributeLists.Count > 0 || accessor.ContainsDirectives))
        {
            return null;
        }

        if (model.GetDeclaredSymbol(property, cancellationToken) is not
            {
                IsAbstract: false, IsVirtual: false, IsOverride: false,
                GetMethod.DeclaredAccessibility: Accessibility.Public,
                SetMethod.DeclaredAccessibility: Accessibility.Private
            } symbol || PrivateMemberAccess.HasDynamicAccess(model.Compilation, symbol, cancellationToken))
        {
            return null;
        }

        return accessors.Accessors.FirstOrDefault(accessor =>
            accessor.Kind() is SyntaxKind.SetAccessorDeclaration or SyntaxKind.InitAccessorDeclaration);
    }
}
