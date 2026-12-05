using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture;

/// <summary>
/// Seals classes whose accessibility and existing uses permit sealing.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(SealClassCodeFixProvider)), Shared]
public sealed class SealClassCodeFixProvider : CodeFixProvider
{
    private const string Title = "Seal the class";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds =>
    [
        DomainDiagnosticIds.ConcreteDomainClass, DomainDiagnosticIds.ImmutableValueObject, DomainDiagnosticIds.ImmutableEnumeration,
        DomainDiagnosticIds.ImmutableDomainEvent, DomainDiagnosticIds.ImmutableIdentifier
    ];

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
            var span = diagnostic.Location.SourceSpan;
            if (!diagnostic.Properties.ContainsKey(ArchitectureDiagnosticProperties.SealClass)
                || root.FindToken(span.Start).Parent is not TypeDeclarationSyntax declaration
                || declaration.Identifier.Span != span
                || model.GetDeclaredSymbol(declaration, token) is not
                { TypeKind: TypeKind.Class, IsAbstract: false, IsSealed: false, IsStatic: false } type
                || !ClosedTypeEdit.HasClosedAccessibility(type, model.Compilation)
                || type.GetMembers().Any(NeedsInheritance)
                || (await SymbolFinder.FindDerivedClassesAsync(type, context.Document.Project.Solution,
                    cancellationToken: token).ConfigureAwait(false)).Any())
            {
                continue;
            }

            var replacement = AddSealed(declaration);
            context.RegisterCodeFixFromCandidate(Title, await CompiledDeclarationEdit.TryCreateAsync(context.Document,
                root.ReplaceNode(declaration, replacement), token).ConfigureAwait(false), diagnostic);
        }
    }

    private static bool NeedsInheritance(ISymbol member) =>
        !member.IsImplicitlyDeclared && !member.IsOverride
        && (member.IsVirtual || member.DeclaredAccessibility is
            Accessibility.Protected or Accessibility.ProtectedAndInternal or Accessibility.ProtectedOrInternal);

    private static TypeDeclarationSyntax AddSealed(TypeDeclarationSyntax declaration)
    {
        var trimmed = declaration.WithoutLeadingTrivia();
        var partial = trimmed.Modifiers.IndexOf(SyntaxKind.PartialKeyword);
        var index = partial >= 0 ? partial : trimmed.Modifiers.Count;
        var modifiers = trimmed.Modifiers.Insert(index, SyntaxFactory.Token(SyntaxKind.SealedKeyword));
        return trimmed.WithModifiers(modifiers).WithLeadingTrivia(declaration.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);
    }
}
