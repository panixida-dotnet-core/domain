using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture;

internal static class ConstructorUses
{
    internal static async Task<bool> ArePreservedByPrivacyAsync(IMethodSymbol constructor, Project project, CancellationToken token)
    {
        var type = constructor.ContainingType;
        var hasFactory = false;
        var references = await SymbolFinder.FindReferencesAsync(constructor, project.Solution, token).ConfigureAwait(false);
        foreach (var reference in references.SelectMany(item => item.Locations))
        {
            if (reference.IsCandidateLocation || reference.Document.Project.Id != project.Id)
            {
                return false;
            }

            var model = (await reference.Document.GetSemanticModelAsync(token).ConfigureAwait(false))!;
            var location = reference.Location.SourceSpan.Start;
            var enclosing = model.GetEnclosingSymbol(location, token);
            if (!IsInsideType(enclosing, type))
            {
                return false;
            }

            hasFactory |= enclosing is IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary } method
                && SymbolEqualityComparer.Default.Equals(method.ContainingType, type)
                && SymbolEqualityComparer.Default.Equals(method.ReturnType, type);
        }

        return hasFactory && !await HasIndirectConstructionAsync(type, project.Solution, token).ConfigureAwait(false);
    }

    private static bool IsInsideType(ISymbol? symbol, INamedTypeSymbol type)
    {
        for (var current = symbol?.ContainingType; current is not null; current = current.ContainingType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, type))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> HasIndirectConstructionAsync(INamedTypeSymbol type, Solution solution, CancellationToken token)
    {
        var references = await SymbolFinder.FindReferencesAsync(type, solution, token).ConfigureAwait(false);
        foreach (var reference in references.SelectMany(item => item.Locations))
        {
            var root = (await reference.Document.GetSyntaxRootAsync(token).ConfigureAwait(false))!;
            var node = root.FindNode(reference.Location.SourceSpan, getInnermostNodeForTie: true);
            if (node.FirstAncestorOrSelf<TypeOfExpressionSyntax>() is not null)
            {
                return true;
            }

            var typeArguments = node.FirstAncestorOrSelf<TypeArgumentListSyntax>();
            var creation = node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>();
            if (typeArguments?.Parent is GenericNameSyntax || creation is not null)
            {
                var model = (await reference.Document.GetSemanticModelAsync(token).ConfigureAwait(false))!;
                if (typeArguments?.Parent is GenericNameSyntax name && model.GetSymbolInfo(name, token).Symbol is IMethodSymbol
                    || creation is not null && model.GetOperation(creation, token) is IDynamicObjectCreationOperation)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
