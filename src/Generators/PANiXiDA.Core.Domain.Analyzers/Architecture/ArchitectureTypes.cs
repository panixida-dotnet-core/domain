using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Analyzers.State.Types;
using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

internal sealed class ArchitectureTypes(Compilation compilation)
{
    private readonly DomainStateTypes stateTypes = new(compilation);
    private readonly INamedTypeSymbol? identifier = compilation.GetTypeByMetadataName(TypeMetadataNames.StronglyTypedId);
    private readonly INamedTypeSymbol? entity = compilation.GetTypeByMetadataName(TypeMetadataNames.Entity);
    private readonly INamedTypeSymbol? entityBase = compilation.GetTypeByMetadataName(TypeMetadataNames.EntityBase);
    private readonly INamedTypeSymbol? aggregateRoot = compilation.GetTypeByMetadataName(TypeMetadataNames.AggregateRoot);
    private readonly INamedTypeSymbol? valueObject = compilation.GetTypeByMetadataName(TypeMetadataNames.ValueObject);
    private readonly INamedTypeSymbol? enumeration = compilation.GetTypeByMetadataName(TypeMetadataNames.Enumeration);
    private readonly INamedTypeSymbol? domainEvent = compilation.GetTypeByMetadataName(TypeMetadataNames.DomainEvent);
    private readonly INamedTypeSymbol? repository = compilation.GetTypeByMetadataName(TypeMetadataNames.Repository);
    private readonly INamedTypeSymbol? specification = compilation.GetTypeByMetadataName(TypeMetadataNames.Specification);
    private readonly INamedTypeSymbol? asyncEnumerable = compilation.GetTypeByMetadataName(TypeMetadataNames.AsyncEnumerable);
    private readonly INamedTypeSymbol? lazy = compilation.GetTypeByMetadataName(TypeMetadataNames.Lazy);
    private readonly ImmutableArray<INamedTypeSymbol> compilerGeneratedAttributes = compilation.GetTypesByMetadataName(TypeMetadataNames.CompilerGeneratedAttribute);
    private readonly ImmutableArray<INamedTypeSymbol> generatedCodeAttributes = compilation.GetTypesByMetadataName(TypeMetadataNames.GeneratedCodeAttribute);

    internal bool HasDomainContract => identifier is not null;

    internal bool IsIdentifier(ITypeSymbol type) => Implements(type, identifier);

    internal bool IsEntity(ITypeSymbol type) => Implements(type, entity);

    internal bool IsAggregateRoot(ITypeSymbol type) => Implements(type, aggregateRoot);

    internal bool IsValueObject(ITypeSymbol type) => DerivesFrom(type, valueObject);

    internal bool IsEnumeration(ITypeSymbol type) => DerivesFrom(type, enumeration);

    internal bool IsDomainEvent(ITypeSymbol type) => DerivesFrom(type, domainEvent);

    internal bool IsRepository(ITypeSymbol type) => Implements(type, repository);

    internal bool IsLazy(ITypeSymbol type) => Matches(type, lazy);

    internal bool IsCompilerGeneratedAttribute(AttributeData attribute) =>
        compilerGeneratedAttributes.Any(type => SymbolEqualityComparer.Default.Equals(type, attribute.AttributeClass));

    internal bool IsGeneratedCodeAttribute(AttributeData attribute) =>
        generatedCodeAttributes.Any(type => SymbolEqualityComparer.Default.Equals(type, attribute.AttributeClass));

    internal bool IsDomainValue(ITypeSymbol type) =>
        IsValueObject(type) || IsEnumeration(type) || IsIdentifier(type);

    internal bool IsImmutableCollection(ITypeSymbol type) => stateTypes.IsStandardImmutableCollection(type);

    internal bool IsSynchronousCollection(ITypeSymbol type) =>
        Implements(type, compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable));

    internal bool IsCollectionView(ITypeSymbol type) => stateTypes.IsMemoryView(type);

    internal IEnumerable<INamedTypeSymbol> GetClosedRepositoryContracts(INamedTypeSymbol type) =>
        GetRepositoryContracts(type).Where(contract => !ContainsTypeParameter(contract));

    internal IEnumerable<INamedTypeSymbol> GetRepositoryContracts(INamedTypeSymbol type) =>
        type.AllInterfaces.Where(contract => Matches(contract, repository));

    internal ITypeSymbol? GetOwnerIdentifier(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (Matches(current, entityBase))
            {
                return current.TypeArguments[0];
            }
        }

        return null;
    }

    internal IEnumerable<ITypeSymbol> GetSpecifications(ITypeSymbol type) =>
        SelfAndInterfaces(type).Where(item => Matches(item, specification)).Select(item => item.TypeArguments[0]);

    internal IEnumerable<ITypeSymbol> GetCollectionElements(ITypeSymbol type, bool includeAsync) =>
        SelfAndInterfaces(type)
            .Where(item => item.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                || includeAsync && Matches(item, asyncEnumerable))
            .Select(item => item.TypeArguments[0]);

    internal static ITypeSymbol UnwrapNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    internal static bool Matches(ITypeSymbol type, ITypeSymbol? expected) =>
        expected is not null && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, expected);

    internal static bool ContainsArgument(ITypeSymbol container, ITypeSymbol candidate) =>
        DomainStateTypes.GetTypeArguments(container).Any(argument =>
            SymbolEqualityComparer.Default.Equals(argument, candidate) || ContainsArgument(argument, candidate));

    private static bool ContainsTypeParameter(ITypeSymbol type) =>
        type is ITypeParameterSymbol || DomainStateTypes.GetTypeArguments(type).Any(ContainsTypeParameter);

    private static bool Implements(ITypeSymbol type, INamedTypeSymbol? contract) =>
        contract is not null && EnumerateConstraints(type)
            .Any(candidate => Matches(candidate, contract) || candidate.AllInterfaces.Any(item => Matches(item, contract)));

    private static IEnumerable<INamedTypeSymbol> SelfAndInterfaces(ITypeSymbol type) =>
        EnumerateConstraints(type).SelectMany(candidate => candidate is INamedTypeSymbol named
            ? candidate.AllInterfaces.Add(named)
            : candidate.AllInterfaces).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    private static bool DerivesFrom(ITypeSymbol type, INamedTypeSymbol? baseType) =>
        baseType is not null && EnumerateConstraints(type).Any(candidate => HasBaseType(candidate, baseType));

    private static bool HasBaseType(ITypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Matches(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<ITypeSymbol> EnumerateConstraints(ITypeSymbol type)
    {
        yield return type;
        if (type is not ITypeParameterSymbol parameter)
        {
            yield break;
        }

        var pending = new Stack<ITypeSymbol>(parameter.ConstraintTypes);
        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { type };
        while (pending.Count > 0)
        {
            var constraint = pending.Pop();
            if (!visited.Add(constraint))
            {
                continue;
            }

            yield return constraint;
            if (constraint is ITypeParameterSymbol other)
            {
                foreach (var bound in other.ConstraintTypes)
                {
                    pending.Push(bound);
                }
            }
        }
    }
}
