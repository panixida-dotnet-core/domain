using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Types;

internal sealed partial class DomainStateTypes
{
    internal bool HasEntityContract => entity is not null;

    internal bool IsEntity(ITypeSymbol type)
    {
        return Implements(type, entity);
    }

    internal bool IsAggregateRoot(ITypeSymbol type)
    {
        return Implements(type, aggregateRoot);
    }

    internal bool ContainsAggregateRoot(ITypeSymbol type)
    {
        return ContainsAggregateRoot(type, new HashSet<ISymbol>(SymbolEqualityComparer.Default));
    }

    internal bool IsAllowedState(ITypeSymbol type, bool allowEntities)
    {
        return IsAllowedState(type, allowEntities, new Dictionary<ISymbol, ITypeSymbol>(SymbolEqualityComparer.Default));
    }

    private bool ContainsAggregateRoot(ITypeSymbol type, HashSet<ISymbol> visitedCollectionTypes)
    {
        if (IsAggregateRoot(type) || GetTypeArguments(type).Any(argument => ContainsAggregateRoot(argument, visitedCollectionTypes)))
        {
            return true;
        }

        return IsCollection(type) && visitedCollectionTypes.Add(type.OriginalDefinition)
            && GetCollectionElements(type).Any(element => ContainsAggregateRoot(element, visitedCollectionTypes));
    }

    private bool IsAllowedState(ITypeSymbol type, bool allowEntities, Dictionary<ISymbol, ITypeSymbol> ancestors)
    {
        if (IsEntity(type))
        {
            return allowEntities;
        }

        if (type.TypeKind == TypeKind.Error || Implements(type, identifier)
            || DerivesFrom(type, valueObject) || DerivesFrom(type, enumeration))
        {
            return true;
        }

        if (Matches(type, keyValuePair) || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || type is IArrayTypeSymbol || IsMemoryView(type))
        {
            return GetTypeArguments(type).All(item => IsAllowedState(item, allowEntities, ancestors));
        }

        var definition = type.OriginalDefinition;
        if (ancestors.TryGetValue(definition, out var ancestor) && !ContainsTypeArgument(ancestor, type))
        {
            return false;
        }

        ancestors[definition] = type;
        var collectionElements = GetCollectionElements(type).ToArray();
        var allowed = collectionElements.Length > 0
            && collectionElements.All(item => IsAllowedState(item, allowEntities, ancestors));

        if (ancestor is null)
        {
            ancestors.Remove(definition);
        }
        else
        {
            ancestors[definition] = ancestor;
        }

        return allowed;
    }

    private static bool ContainsTypeArgument(ITypeSymbol container, ITypeSymbol candidate)
    {
        return GetTypeArguments(container).Any(argument =>
            SymbolEqualityComparer.Default.Equals(argument, candidate) || ContainsTypeArgument(argument, candidate));
    }

    private static bool Implements(ITypeSymbol type, INamedTypeSymbol? expected)
    {
        return expected is not null && (Matches(type, expected) || type.AllInterfaces.Any(item => Matches(item, expected)));
    }

    private static bool DerivesFrom(ITypeSymbol type, INamedTypeSymbol? expected)
    {
        if (expected is null)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Matches(current, expected))
            {
                return true;
            }
        }

        return type is ITypeParameterSymbol parameter
            && parameter.ConstraintTypes.Any(constraint => DerivesFrom(constraint, expected));
    }
}
