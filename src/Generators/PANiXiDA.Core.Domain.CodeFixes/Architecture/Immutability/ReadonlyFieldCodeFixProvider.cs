using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;

using PANiXiDA.Core.Domain.CodeFixes.Architecture.Editing;
using PANiXiDA.Core.Domain.CodeFixes.Architecture.Immutability;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture;

/// <summary>
/// Marks private fields as readonly when their existing use is compatible with that restriction.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ReadonlyFieldCodeFixProvider)), Shared]
public sealed class ReadonlyFieldCodeFixProvider : CodeFixProvider
{
    private const string Title = "Make the field readonly";
    private static readonly FixAllProvider FixAll = DeclarationEdit.CreateFixAll(FindEditAsync);

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DomainDiagnosticIds.ImmutableValueObject, DomainDiagnosticIds.ImmutableEnumeration,
        DomainDiagnosticIds.ImmutableDomainEvent, DomainDiagnosticIds.ImmutableIdentifier, DomainDiagnosticIds.ImmutableStaticState
    ];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => FixAll;

    /// <inheritdoc />
    public override Task RegisterCodeFixesAsync(CodeFixContext context) =>
        DeclarationEdit.RegisterFixesAsync(context, Title, FindEditAsync);

    private static async Task<DeclarationEdit?> FindEditAsync(Document document, SemanticModel model, SyntaxNode root,
        Diagnostic diagnostic, CancellationToken token)
    {
        var solution = document.Project.Solution;
        if (!diagnostic.Properties.ContainsKey(ArchitectureDiagnosticProperties.ReadonlyField)
            || FindField(root, model, diagnostic, token) is not { } candidate
            || PrivateMemberAccess.HasDynamicAccess(model.Compilation, candidate.Symbol, token)
            || candidate.Symbol.IsStatic && await PrivateMemberAccess.HasTypeLiteralAsync(solution, candidate.Symbol.ContainingType, token)
                .ConfigureAwait(false)
            || await UsesValueReceiverAsync(solution, candidate.Symbol, token).ConfigureAwait(false))
        {
            return null;
        }

        return new DeclarationEdit(candidate.Declaration, AddReadonly);
    }

    private static FieldDeclarationSyntax AddReadonly(SyntaxNode node) =>
        ((FieldDeclarationSyntax)node).WithoutLeadingTrivia().AddModifiers(SyntaxFactory.Token(SyntaxKind.ReadOnlyKeyword))
            .WithLeadingTrivia(node.GetLeadingTrivia()).WithAdditionalAnnotations(Formatter.Annotation);

    private static async Task<bool> UsesValueReceiverAsync(Solution solution, IFieldSymbol field, CancellationToken token)
    {
        if (!field.Type.IsValueType)
        {
            return false;
        }

        var references = await SymbolFinder.FindReferencesAsync(field, solution, token).ConfigureAwait(false);
        foreach (var location in references.SelectMany(item => item.Locations).Select(reference => reference.Location))
        {
            var root = await location.SourceTree!.GetRootAsync(token).ConfigureAwait(false);
            var node = root.FindNode(location.SourceSpan, getInnermostNodeForTie: true);
            var expression = node.Parent is MemberAccessExpressionSyntax { Name: var name } qualified && name == node ? qualified : node;

            if (expression.Parent is MemberAccessExpressionSyntax { Expression: var receiver } && receiver == expression)
            {
                return true;
            }
        }

        return false;
    }

    private static (FieldDeclarationSyntax Declaration, IFieldSymbol Symbol)? FindField(SyntaxNode root, SemanticModel model, Diagnostic diagnostic, CancellationToken token)
    {
        var span = diagnostic.Location.SourceSpan;
        if (root.FindToken(span.Start).Parent is not VariableDeclaratorSyntax
            {
                Parent: VariableDeclarationSyntax
                {
                    Variables.Count: 1,
                    Parent: FieldDeclarationSyntax { AttributeLists.Count: 0 } declaration
                }
            } variable
            || variable.Identifier.Span != span
            || model.GetDeclaredSymbol(variable, token) is not IFieldSymbol
            {
                DeclaredAccessibility: Accessibility.Private, IsVolatile: false,
                IsReadOnly: false, RefKind: RefKind.None
            } field
            || !SupportsReadonlyAccess(field.Type))
        {
            return null;
        }

        return (declaration, field);
    }

    private static bool SupportsReadonlyAccess(ITypeSymbol type) =>
        type.IsReferenceType || type.TypeKind == TypeKind.Enum || type is INamedTypeSymbol { IsReadOnly: true };
}
