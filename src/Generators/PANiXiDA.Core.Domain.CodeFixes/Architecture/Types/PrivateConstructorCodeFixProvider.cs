using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.CodeFixes.Architecture.Editing;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture.Types;

/// <summary>
/// Makes constructors private when existing construction stays within the type.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PrivateConstructorCodeFixProvider)), Shared]
public sealed class PrivateConstructorCodeFixProvider : CodeFixProvider
{
    private const string Title = "Make the constructor private";
    private static readonly FixAllProvider FixAll = DeclarationEdit.CreateFixAll(FindEditAsync);

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => [DomainDiagnosticIds.DomainObjectConstructor];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => FixAll;

    /// <inheritdoc />
    public override Task RegisterCodeFixesAsync(CodeFixContext context) =>
        DeclarationEdit.RegisterFixesAsync(context, Title, FindEditAsync);

    private static async Task<DeclarationEdit?> FindEditAsync(Document document, SemanticModel model, SyntaxNode root,
        Diagnostic diagnostic, CancellationToken token)
    {
        var span = diagnostic.Location.SourceSpan;
        var declaration = root.FindToken(span.Start).Parent;
        var constructor = FindConstructor(model, declaration, span, token);
        if (diagnostic.Properties.ContainsKey(ArchitectureDiagnosticProperties.GeneratedConstructor)
            || constructor is not { DeclaredAccessibility: not Accessibility.Private, ContainingType: { IsSealed: true } type }
            || !constructor.GetAttributes().IsEmpty || !type.GetAttributes().IsEmpty
            || !ClosedTypeEdit.HasClosedAccessibility(type, model.Compilation)
            || !await ConstructorUses.ArePreservedByPrivacyAsync(constructor, document.Project, token).ConfigureAwait(false))
        {
            return null;
        }

        return new DeclarationEdit(declaration!, node => ReplaceConstructor(document, node).WithAdditionalAnnotations(Formatter.Annotation));
    }

    private static IMethodSymbol? FindConstructor(SemanticModel model, SyntaxNode? declaration,
        TextSpan span, CancellationToken token) => declaration switch
        {
            ConstructorDeclarationSyntax explicitConstructor when explicitConstructor.Identifier.Span == span =>
                model.GetDeclaredSymbol(explicitConstructor, token),
            TypeDeclarationSyntax type when type.Identifier.Span == span && CanDeclareDefaultConstructor(type) =>
                model.GetDeclaredSymbol(type, token)!.InstanceConstructors.FirstOrDefault(constructor => constructor.Parameters.IsEmpty),
            _ => null
        };

    private static bool CanDeclareDefaultConstructor(TypeDeclarationSyntax type) =>
        type.OpenBraceToken.Span.Length > 0
        && (type.ParameterList is null
            || type is ClassDeclarationSyntax { ParameterList: { Parameters.Count: 0 } parameters }
                && parameters.DescendantTrivia().All(trivia =>
                    trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia))
                && type.BaseList?.Types.Any(item => item is PrimaryConstructorBaseTypeSyntax) != true);

    private static SyntaxNode ReplaceConstructor(Document document, SyntaxNode declaration)
    {
        if (declaration is ConstructorDeclarationSyntax constructor)
        {
            return SyntaxGenerator.GetGenerator(document).WithAccessibility(constructor, Accessibility.Private);
        }

        var type = (TypeDeclarationSyntax)declaration;
        var replacement = SyntaxFactory.ConstructorDeclaration(type.Identifier.WithoutTrivia())
            .AddModifiers(SyntaxFactory.Token(SyntaxKind.PrivateKeyword))
            .WithBody(SyntaxFactory.Block());
        return type.WithParameterList(null).WithMembers(type.Members.Insert(0, replacement));
    }
}
