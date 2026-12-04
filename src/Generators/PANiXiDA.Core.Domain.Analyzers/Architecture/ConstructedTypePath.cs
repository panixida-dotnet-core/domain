using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

internal sealed class ConstructedTypePath
{
    private const int MaximumGrowingTransitions = 16;

    private readonly Stack<ITypeSymbol> ancestors = new();

    internal bool TryEnter(ITypeSymbol type)
    {
        if (ancestors.Count >= MaximumGrowingTransitions
            && ancestors.Count(ancestor => GrowsFrom(ancestor, type)) >= MaximumGrowingTransitions)
        {
            return false;
        }

        ancestors.Push(type);
        return true;
    }

    internal void Leave()
    {
        ancestors.Pop();
    }

    private static bool GrowsFrom(ITypeSymbol ancestor, ITypeSymbol current) =>
        SymbolEqualityComparer.Default.Equals(ancestor.OriginalDefinition, current.OriginalDefinition)
        && DomainStateTypes.GetTypeArguments(ancestor).Any(argument =>
            DomainStateTypes.GetTypeArguments(current).Any(wrapper => ArchitectureTypes.ContainsArgument(wrapper, argument)));
}
