using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Generators.State;

internal sealed class DomainStateTypes(Compilation compilation)
{
    private static readonly HashSet<string> ImmutableCopyMethods = new(StringComparer.Ordinal)
    {
        "ToImmutableArray", "ToImmutableList", "ToImmutableHashSet", "ToImmutableSortedSet",
        "ToImmutableDictionary", "ToImmutableSortedDictionary", "ToFrozenSet", "ToFrozenDictionary"
    };

    private static readonly HashSet<string> EnumerableElementMethods = new(StringComparer.Ordinal)
    {
        "First", "FirstOrDefault", "Last", "LastOrDefault", "Single", "SingleOrDefault", "ElementAt", "ElementAtOrDefault"
    };

    private static readonly HashSet<string> EnumerableElementPreservingMethods = new(StringComparer.Ordinal)
    {
        "AsEnumerable", "Cast", nameof(Enumerable.Distinct), "DistinctBy", "Reverse", "Order", "OrderDescending",
        "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending"
    };

    private static readonly HashSet<string> EnumerableSelectionMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.Skip), nameof(Enumerable.Take), "SkipLast", "TakeLast", nameof(Enumerable.OfType)
    };

    private static readonly HashSet<string> EnumerableElementAdditionMethods = new(StringComparer.Ordinal)
    {
        "Append", "Prepend", nameof(Enumerable.Concat), nameof(Enumerable.DefaultIfEmpty)
    };

    private static readonly string[] ImmutableCollectionNames =
    [
        "System.Collections.Immutable.ImmutableArray`1",
        "System.Collections.Immutable.ImmutableList`1",
        "System.Collections.Immutable.ImmutableHashSet`1",
        "System.Collections.Immutable.ImmutableSortedSet`1",
        "System.Collections.Immutable.ImmutableDictionary`2",
        "System.Collections.Immutable.ImmutableSortedDictionary`2",
        "System.Collections.Immutable.ImmutableQueue`1",
        "System.Collections.Immutable.ImmutableStack`1"
    ];

    private static readonly string[] ImmutableFactoryNames =
        [.. ImmutableCollectionNames.Select(name => name.Substring(0, name.IndexOf('`')))];

    private static readonly string[] ReadOnlyWrapperNames =
    [
        "System.Collections.ObjectModel.ReadOnlyCollection`1",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2",
        "System.Collections.ObjectModel.ReadOnlyObservableCollection`1",
        "System.Collections.ObjectModel.ReadOnlySet`1"
    ];

    private static readonly string[] ProtectedCollectionNames =
    [
        "System.Collections.Frozen.FrozenSet`1",
        "System.Collections.Frozen.FrozenDictionary`2",
        .. ImmutableCollectionNames
    ];

    private static readonly string[] ElementRetainingCollectionNames =
    [
        "System.Collections.Concurrent.ConcurrentBag`1",
        "System.Collections.Concurrent.ConcurrentDictionary`2",
        "System.Collections.Concurrent.ConcurrentQueue`1",
        "System.Collections.Concurrent.ConcurrentStack`1",
        "System.Collections.Generic.Dictionary`2",
        "System.Collections.Generic.HashSet`1",
        "System.Collections.Generic.LinkedList`1",
        "System.Collections.Generic.List`1",
        "System.Collections.Generic.Queue`1",
        "System.Collections.Generic.SortedDictionary`2",
        "System.Collections.Generic.SortedList`2",
        "System.Collections.Generic.SortedSet`1",
        "System.Collections.Generic.Stack`1",
        "System.Collections.ObjectModel.Collection`1",
        "System.Collections.ObjectModel.ObservableCollection`1"
    ];

    private static readonly string[] ReadOnlyInterfaceNames =
    [
        "System.Collections.IEnumerable",
        "System.Collections.Generic.IEnumerable`1",
        "System.Collections.Generic.IAsyncEnumerable`1",
        "System.Collections.Generic.IReadOnlyCollection`1",
        "System.Collections.Generic.IReadOnlyList`1",
        "System.Collections.Generic.IReadOnlyDictionary`2",
        "System.Collections.Generic.IReadOnlySet`1",
        "System.Collections.Immutable.IImmutableList`1",
        "System.Collections.Immutable.IImmutableSet`1",
        "System.Collections.Immutable.IImmutableDictionary`2",
        "System.Collections.Immutable.IImmutableQueue`1",
        "System.Collections.Immutable.IImmutableStack`1"
    ];

    private readonly INamedTypeSymbol? aggregateRoot =
        compilation.GetTypeByMetadataName("PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot");
    private readonly INamedTypeSymbol? entity =
        compilation.GetTypeByMetadataName("PANiXiDA.Core.Domain.Entities.IEntity");
    private readonly INamedTypeSymbol? enumeration =
        compilation.GetTypeByMetadataName("PANiXiDA.Core.Domain.Enumerations.Enumeration`1");
    private readonly INamedTypeSymbol? identifier =
        compilation.GetTypeByMetadataName("PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId");
    private readonly INamedTypeSymbol? valueObject =
        compilation.GetTypeByMetadataName("PANiXiDA.Core.Domain.ValueObjects.ValueObject");
    private readonly INamedTypeSymbol? enumerable = compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable);
    private readonly INamedTypeSymbol? genericEnumerable =
        compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
    private readonly INamedTypeSymbol? asyncEnumerable =
        compilation.GetTypeByMetadataName("System.Collections.Generic.IAsyncEnumerable`1");
    private readonly INamedTypeSymbol? keyValuePair = compilation.GetTypeByMetadataName("System.Collections.Generic.KeyValuePair`2");
    private readonly INamedTypeSymbol? keyValuePairFactory = compilation.GetTypeByMetadataName("System.Collections.Generic.KeyValuePair");
    private readonly HashSet<ISymbol> protectedCollections = ResolveTypes(compilation, ProtectedCollectionNames);
    private readonly HashSet<ISymbol> readOnlyWrappers = ResolveTypes(compilation, ReadOnlyWrapperNames);
    private readonly HashSet<ISymbol> elementRetainingCollections = ResolveTypes(compilation, ElementRetainingCollectionNames);
    private readonly HashSet<ISymbol> immutableCollections = ResolveTypes(compilation, ImmutableCollectionNames);
    private readonly HashSet<ISymbol> immutableFactories = ResolveTypes(compilation, ImmutableFactoryNames);
    private readonly HashSet<ISymbol> protectedCopyFactories = ResolveTypes(compilation,
        [.. ImmutableFactoryNames, "System.Collections.Frozen.FrozenSet", "System.Collections.Frozen.FrozenDictionary", "System.Linq.ImmutableArrayExtensions"]);
    private readonly HashSet<ISymbol> readOnlyInterfaces = ResolveTypes(compilation, ReadOnlyInterfaceNames);
    private readonly HashSet<ISymbol> readOnlyViews = ResolveTypes(compilation, ["System.ReadOnlySpan`1", "System.ReadOnlyMemory`1"]);
    private readonly HashSet<ISymbol> mutableViews = ResolveTypes(compilation, ["System.Span`1", "System.Memory`1"]);
    private readonly HashSet<ISymbol> taskTypes = ResolveTypes(compilation, ["System.Threading.Tasks.Task`1", "System.Threading.Tasks.ValueTask`1"]);
    private readonly HashSet<ISymbol> taskFactoryTypes = ResolveTypes(compilation, ["System.Threading.Tasks.Task", "System.Threading.Tasks.ValueTask"]);
    private readonly INamedTypeSymbol? valueTaskType = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");
    private readonly INamedTypeSymbol? tupleFactory = compilation.GetTypeByMetadataName("System.Tuple");
    private readonly HashSet<ISymbol> referenceTupleTypes = ResolveTypes(compilation,
        Enumerable.Range(1, 8).Select(arity => $"System.Tuple`{arity}"));
    private readonly HashSet<ISymbol> comparerTypes = ResolveTypes(compilation,
        ["System.Collections.Generic.Comparer`1", "System.Collections.Generic.EqualityComparer`1"]);
    private readonly INamedTypeSymbol? equatableType = compilation.GetTypeByMetadataName("System.IEquatable`1");
    private readonly INamedTypeSymbol? stringComparerType = compilation.GetTypeByMetadataName("System.StringComparer");
    private readonly INamedTypeSymbol? listType = compilation.GetTypeByMetadataName("System.Collections.Generic.List`1");
    private readonly HashSet<ISymbol> indexedConstructorTypes = ResolveTypes(compilation,
        ["System.Collections.Generic.List`1", "System.Collections.ObjectModel.ReadOnlyCollection`1",
            "System.Collections.ObjectModel.ReadOnlyObservableCollection`1"]);
    private readonly INamedTypeSymbol? enumerableMethods = compilation.GetTypeByMetadataName("System.Linq.Enumerable");
    private readonly INamedTypeSymbol? immutableArrayMethods = compilation.GetTypeByMetadataName("System.Linq.ImmutableArrayExtensions");
    private readonly INamedTypeSymbol? memoryExtensions = compilation.GetTypeByMetadataName("System.MemoryExtensions");

    internal bool HasEntityContract => entity is not null;

    internal bool UsesTypedValueEquality(ITypeSymbol type)
    {
        return type.SpecialType == SpecialType.None && !IsImmutableCollectionType(type) && !IsMemoryView(type)
            && type.AllInterfaces.Any(candidate => Matches(candidate, equatableType)
                && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], type));
    }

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

    internal bool IsCollection(ITypeSymbol type)
    {
        return type.SpecialType != SpecialType.System_String
            && (type is IArrayTypeSymbol || IsMemoryView(type) || Implements(type, enumerable) || Implements(type, asyncEnumerable));
    }

    internal bool ContainsCollection(ITypeSymbol type)
    {
        return IsCollection(type) || GetTypeArguments(type).Any(ContainsCollection);
    }

    internal bool ContainsMutableCollection(ITypeSymbol type)
    {
        return ContainsUnprotectedCollection(type, allowReadOnlyInterfaces: true);
    }

    internal bool ContainsUnprotectedCollection(ITypeSymbol type)
    {
        return ContainsUnprotectedCollection(type, allowReadOnlyInterfaces: false);
    }

    internal bool IsReadOnlyView(ITypeSymbol type)
    {
        return readOnlyViews.Contains(type.OriginalDefinition);
    }

    internal bool IsMemoryView(ITypeSymbol type)
    {
        return IsReadOnlyView(type) || mutableViews.Contains(type.OriginalDefinition);
    }

    internal bool HasErasedType(ITypeSymbol type)
    {
        return type.SpecialType == SpecialType.System_Object
            || type.TypeKind is TypeKind.Dynamic or TypeKind.Interface
            || GetTypeArguments(type).Any(HasErasedType);
    }

    internal bool IsTaskType(INamedTypeSymbol type)
    {
        return taskTypes.Contains(type.OriginalDefinition);
    }

    internal bool IsTaskResultFactory(IMethodSymbol method)
    {
        return method.Name == "FromResult" && taskFactoryTypes.Contains(method.ContainingType);
    }

    internal bool IsValueTaskResultConstructor(IMethodSymbol constructor)
    {
        return valueTaskType is not null
            && SymbolEqualityComparer.Default.Equals(valueTaskType, constructor.ContainingType.OriginalDefinition)
            && constructor.Parameters.Length == 1
            && SymbolEqualityComparer.Default.Equals(constructor.OriginalDefinition.Parameters[0].Type, valueTaskType.TypeParameters[0]);
    }

    internal bool IsImmutableCollectionType(ITypeSymbol type)
    {
        return immutableCollections.Contains(type.OriginalDefinition);
    }

    internal bool IsDefaultComparer(IPropertySymbol property)
    {
        return property is { Name: "Default", IsStatic: true } && comparerTypes.Contains(property.ContainingType.OriginalDefinition);
    }

    internal bool IsOrdinalIgnoreCaseComparer(IPropertySymbol property)
    {
        return property.Name == nameof(StringComparer.OrdinalIgnoreCase)
            && SymbolEqualityComparer.Default.Equals(property.ContainingType, stringComparerType);
    }

    internal bool IsReferenceTuple(ITypeSymbol type)
    {
        return referenceTupleTypes.Contains(type.OriginalDefinition);
    }

    internal bool IsReferenceTupleFactory(IMethodSymbol method)
    {
        return method.Name == "Create" && SymbolEqualityComparer.Default.Equals(method.ContainingType, tupleFactory)
            && IsReferenceTuple(method.ReturnType);
    }

    internal bool IsImmutableElementFactory(IMethodSymbol method)
    {
        return method.Name is "Create" or "CreateRange"
            && immutableFactories.Contains(method.ContainingType)
            && method.ReturnType is INamedTypeSymbol result
            && method.Arity == result.Arity
            && IsImmutableCollectionType(result);
    }

    internal bool IsImmutableCollectionCopy(IMethodSymbol method)
    {
        return ImmutableCopyMethods.Contains(method.Name)
            && protectedCopyFactories.Contains(method.ContainingType)
            && IsProtectedCollectionType(method.ReturnType)
            && method.Parameters.All(parameter => parameter.Type.TypeKind != TypeKind.Delegate);
    }

    internal bool IsDictionaryProjection(IMethodSymbol method)
    {
        return method.Name is "ToImmutableDictionary" or "ToImmutableSortedDictionary" or "ToFrozenDictionary"
            && protectedCopyFactories.Contains(method.ContainingType)
            && method.Parameters.Any(parameter => parameter.Type.TypeKind == TypeKind.Delegate);
    }

    internal bool IsKeyValuePair(ITypeSymbol type)
    {
        return Matches(type, keyValuePair);
    }

    internal bool IsKeyValuePairFactory(IMethodSymbol method)
    {
        return method.Name == "Create" && SymbolEqualityComparer.Default.Equals(method.ContainingType, keyValuePairFactory)
            && IsKeyValuePair(method.ReturnType);
    }

    internal bool RetainsConstructorElements(ITypeSymbol type)
    {
        return IsMemoryView(type) || IsReadOnlyWrapper(type) || elementRetainingCollections.Contains(type.OriginalDefinition);
    }

    internal bool IsEnumerableCopy(IMethodSymbol method)
    {
        return method.Name is "ToArray" or "ToList"
            && (Matches(method.ContainingType, enumerableMethods) || Matches(method.ContainingType, immutableArrayMethods));
    }

    internal bool IsEnumerableElementOperator(IMethodSymbol method)
    {
        return EnumerableElementMethods.Contains(method.Name)
            && (Matches(method.ContainingType, enumerableMethods) || Matches(method.ContainingType, immutableArrayMethods));
    }

    internal bool IsEnumerableElementAddition(IMethodSymbol method)
    {
        return EnumerableElementAdditionMethods.Contains(method.Name)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableRepeat(IMethodSymbol method)
    {
        return method.Name == nameof(Enumerable.Repeat) && Matches(method.ContainingType, enumerableMethods);
    }

    internal bool IsEmptySequenceFactory(IMethodSymbol method)
    {
        return method.Name == "Empty" && (method.ContainingType.SpecialType == SpecialType.System_Array
            || Matches(method.ContainingType, enumerableMethods));
    }

    internal bool IsEnumerableProjection(IMethodSymbol method)
    {
        return (method.Name is nameof(Enumerable.Select) or nameof(Enumerable.SelectMany))
            && (Matches(method.ContainingType, enumerableMethods) || Matches(method.ContainingType, immutableArrayMethods));
    }

    internal bool IsEnumerableWhere(IMethodSymbol method)
    {
        return method.Name == "Where" && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableElementPreserving(IMethodSymbol method)
    {
        return EnumerableElementPreservingMethods.Contains(method.Name)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableSelection(IMethodSymbol method)
    {
        return EnumerableSelectionMethods.Contains(method.Name)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsMemoryProjection(IMethodSymbol method)
    {
        return method.Name is "AsMemory" or "AsSpan" && Matches(method.ContainingType, memoryExtensions);
    }

    internal bool IsListType(INamedTypeSymbol type)
    {
        return Matches(type, listType);
    }

    internal bool HasIndexedConstructor(ITypeSymbol type)
    {
        return indexedConstructorTypes.Contains(type.OriginalDefinition);
    }

    internal bool IsReadOnlyCollectionInterface(INamedTypeSymbol type)
    {
        return readOnlyInterfaces.Contains(type.OriginalDefinition);
    }

    internal bool IsProtectedCollectionType(ITypeSymbol type)
    {
        return IsReadOnlyView(type) || IsReadOnlyWrapper(type) || protectedCollections.Contains(type.OriginalDefinition);
    }

    internal bool IsReadOnlyWrapper(ITypeSymbol type)
    {
        return readOnlyWrappers.Contains(type.OriginalDefinition);
    }

    internal static IEnumerable<ITypeSymbol> GetTypeArguments(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            yield return array.ElementType;
        }

        for (var namedType = type as INamedTypeSymbol; namedType is not null; namedType = namedType.ContainingType)
        {
            foreach (var argument in namedType.TypeArguments)
            {
                yield return argument;
            }
        }
    }

    internal IEnumerable<ITypeSymbol> GetCollectionElements(ITypeSymbol? type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return [array.ElementType];
        }

        if (type is INamedTypeSymbol view && IsMemoryView(view))
        {
            return view.TypeArguments;
        }

        IEnumerable<INamedTypeSymbol> interfaces = type switch
        {
            INamedTypeSymbol named => named.AllInterfaces.Add(named),
            ITypeParameterSymbol parameter => parameter.AllInterfaces.Concat(parameter.ConstraintTypes.OfType<INamedTypeSymbol>()),
            _ => []
        };
        return interfaces
            .Where(item => Matches(item, genericEnumerable) || Matches(item, asyncEnumerable))
            .Select(item => item.TypeArguments[0])
            .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default);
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

    private bool ContainsUnprotectedCollection(ITypeSymbol type, bool allowReadOnlyInterfaces)
    {
        if (IsCollection(type)
            && !IsProtectedCollectionType(type)
            && !(allowReadOnlyInterfaces && readOnlyInterfaces.Contains(type.OriginalDefinition)))
        {
            return true;
        }

        return GetTypeArguments(type).Any(item => ContainsUnprotectedCollection(item, allowReadOnlyInterfaces));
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

    private static bool Matches(ITypeSymbol type, INamedTypeSymbol? expected)
    {
        return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, expected);
    }

    private static HashSet<ISymbol> ResolveTypes(Compilation compilation, IEnumerable<string> names)
    {
        return new HashSet<ISymbol>(names.Select(compilation.GetTypeByMetadataName).OfType<ISymbol>(), SymbolEqualityComparer.Default);
    }
}
