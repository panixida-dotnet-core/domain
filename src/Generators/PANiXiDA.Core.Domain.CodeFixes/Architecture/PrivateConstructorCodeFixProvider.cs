using System.Collections.Immutable;
using System.Composition;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture;

/// <summary>
/// Makes constructors private when existing construction stays within the type.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(PrivateConstructorCodeFixProvider)), Shared]
public sealed class PrivateConstructorCodeFixProvider : CodeFixProvider
{
    private const string Title = "Make the constructor private";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => [DomainDiagnosticIds.DomainObjectConstructor];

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
            var declaration = root.FindToken(span.Start).Parent;
            var constructor = FindConstructor(model, declaration, span, token);
            if (constructor is not { DeclaredAccessibility: not Accessibility.Private, ContainingType: { IsSealed: true } type }
                || !constructor.GetAttributes().IsEmpty || !type.GetAttributes().IsEmpty
                || !ClosedTypeEdit.HasClosedAccessibility(type, model.Compilation)
                || !await ConstructorUses.ArePreservedByPrivacyAsync(constructor, context.Document.Project, token).ConfigureAwait(false))
            {
                continue;
            }

            var replacement = ReplaceConstructor(context.Document, declaration!);
            context.RegisterCodeFixFromCandidate(Title, await CompiledDeclarationEdit.TryCreateAsync(context.Document,
                root.ReplaceNode(declaration!, replacement.WithAdditionalAnnotations(Formatter.Annotation)), token).ConfigureAwait(false), diagnostic);
        }
    }

    private static IMethodSymbol? FindConstructor(SemanticModel model, SyntaxNode? declaration,
        TextSpan span, CancellationToken token) => declaration switch
        {
            ConstructorDeclarationSyntax explicitConstructor when explicitConstructor.Identifier.Span == span =>
                model.GetDeclaredSymbol(explicitConstructor, token),
            TypeDeclarationSyntax type when type.Identifier.Span == span && CanDeclareDefaultConstructor(type) =>
                model.GetDeclaredSymbol(type, token)?.InstanceConstructors.FirstOrDefault(constructor =>
                    constructor.Parameters.IsEmpty && constructor.DeclaredAccessibility != Accessibility.Private),
            _ => null
        };

    private static bool CanDeclareDefaultConstructor(TypeDeclarationSyntax type) =>
        type.OpenBraceToken.IsKind(SyntaxKind.OpenBraceToken) && !type.OpenBraceToken.IsMissing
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
