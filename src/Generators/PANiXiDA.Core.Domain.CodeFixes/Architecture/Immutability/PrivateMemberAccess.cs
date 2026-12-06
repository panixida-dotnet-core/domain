using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture.Immutability;

internal static class PrivateMemberAccess
{
    internal static async Task<bool> HasTypeLiteralAsync(Solution solution, INamedTypeSymbol type, CancellationToken token)
    {
        var references = await SymbolFinder.FindReferencesAsync(type, solution, token).ConfigureAwait(false);
        foreach (var reference in references.SelectMany(item => item.Locations))
        {
            var root = (await reference.Document.GetSyntaxRootAsync(token).ConfigureAwait(false))!;
            if (root.FindNode(reference.Location.SourceSpan, getInnermostNodeForTie: true)
                .FirstAncestorOrSelf<TypeOfExpressionSyntax>() is not null)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasDynamicAccess(Compilation compilation, ISymbol member, CancellationToken token)
    {
        var scope = member.ContainingType;
        while (scope.ContainingType is { } outer)
        {
            scope = outer;
        }

        foreach (var declaration in scope.DeclaringSyntaxReferences)
        {
            var root = declaration.GetSyntax(token);
            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            if (root.DescendantNodes().OfType<SimpleNameSyntax>().Any(name =>
                name.Identifier.ValueText == member.Name && model.GetOperation(name.Parent!, token) is IDynamicMemberReferenceOperation))
            {
                return true;
            }
        }

        return false;
    }
}
