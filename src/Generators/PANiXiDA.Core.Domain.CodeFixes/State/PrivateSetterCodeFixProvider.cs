using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.CodeFixes.State;

/// <summary>
/// Changes a private init accessor on an auto-property to a private setter.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PrivateSetterCodeFixProvider)), Shared]
public sealed class PrivateSetterCodeFixProvider : CodeFixProvider
{
    private const string Title = "Use a private setter";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => [DomainDiagnosticIds.WritableState];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var cancellationToken = context.CancellationToken;
        var model = (await context.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false))!;
        var root = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);

        foreach (var diagnostic in context.Diagnostics)
        {
            if (FindPrivateInitializer(root, model, diagnostic, cancellationToken) is { } accessor)
            {
                var setter = CreateSetter(accessor);
                context.RegisterCodeFix(CodeAction.Create(Title, _ =>
                    Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(accessor, setter))), Title), diagnostic);
            }
        }
    }

    private static AccessorDeclarationSyntax? FindPrivateInitializer(SyntaxNode root, SemanticModel model, Diagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var span = diagnostic.Location.SourceSpan;
        if (root.FindToken(span.Start).Parent is not PropertyDeclarationSyntax { AccessorList: { } accessors } property
            || property.Identifier.Span != span || property.Modifiers.Any(SyntaxKind.PartialKeyword)
            || accessors.Accessors.Any(accessor => accessor.Body is not null || accessor.ExpressionBody is not null))
        {
            return null;
        }

        if (model.GetDeclaredSymbol(property, cancellationToken) is not
            {
                IsStatic: false, IsAbstract: false, IsVirtual: false, IsOverride: false,
                GetMethod.DeclaredAccessibility: Accessibility.Public,
                SetMethod: { DeclaredAccessibility: Accessibility.Private, IsInitOnly: true }
            })
        {
            return null;
        }

        return accessors.Accessors.FirstOrDefault(accessor => accessor.IsKind(SyntaxKind.InitAccessorDeclaration));
    }

    private static AccessorDeclarationSyntax CreateSetter(AccessorDeclarationSyntax accessor)
    {
        return SyntaxFactory.AccessorDeclaration(SyntaxKind.SetAccessorDeclaration)
            .WithAttributeLists(accessor.AttributeLists)
            .WithModifiers(accessor.Modifiers)
            .WithKeyword(SyntaxFactory.Token(accessor.Keyword.LeadingTrivia, SyntaxKind.SetKeyword, accessor.Keyword.TrailingTrivia))
            .WithSemicolonToken(accessor.SemicolonToken);
    }
}
