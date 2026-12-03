using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Types;

internal sealed partial class DomainStateTypes(Compilation compilation)
{
    private static readonly HashSet<string> ImmutableCopyMethods = new(StringComparer.Ordinal)
    {
        nameof(ImmutableArray.ToImmutableArray), nameof(ImmutableList.ToImmutableList), nameof(ImmutableHashSet.ToImmutableHashSet),
        nameof(ImmutableSortedSet.ToImmutableSortedSet), nameof(ImmutableDictionary.ToImmutableDictionary),
        nameof(ImmutableSortedDictionary.ToImmutableSortedDictionary), "ToFrozenSet", "ToFrozenDictionary"
    };

    private static readonly HashSet<string> EnumerableElementMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.First), nameof(Enumerable.FirstOrDefault), nameof(Enumerable.Last), nameof(Enumerable.LastOrDefault),
        nameof(Enumerable.Single), nameof(Enumerable.SingleOrDefault), nameof(Enumerable.ElementAt), nameof(Enumerable.ElementAtOrDefault)
    };

    private static readonly HashSet<string> EnumerableElementPreservingMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.AsEnumerable), nameof(Enumerable.Cast), nameof(Enumerable.Distinct), "DistinctBy",
        nameof(Enumerable.Reverse), "Order", "OrderDescending",
        nameof(Enumerable.OrderBy), nameof(Enumerable.OrderByDescending), nameof(Enumerable.ThenBy), nameof(Enumerable.ThenByDescending)
    };

    private static readonly HashSet<string> EnumerableSelectionMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.Skip), nameof(Enumerable.Take), "SkipLast", "TakeLast", nameof(Enumerable.OfType)
    };

    private static readonly HashSet<string> EnumerableElementAdditionMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.Append), nameof(Enumerable.Prepend), nameof(Enumerable.Concat), nameof(Enumerable.DefaultIfEmpty)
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

    private static bool Matches(ITypeSymbol type, INamedTypeSymbol? expected)
    {
        return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, expected);
    }

    private static HashSet<ISymbol> ResolveTypes(Compilation compilation, IEnumerable<string> names)
    {
        return new HashSet<ISymbol>(names.Select(compilation.GetTypeByMetadataName).OfType<ISymbol>(), SymbolEqualityComparer.Default);
    }
}
