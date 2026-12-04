using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.State.Types;

internal sealed partial class DomainStateTypes(Compilation compilation)
{
    private const string ImmutableArrayMetadataName = "System.Collections.Immutable.ImmutableArray`1";
    private const string ImmutableListMetadataName = "System.Collections.Immutable.ImmutableList`1";
    private const string ImmutableHashSetMetadataName = "System.Collections.Immutable.ImmutableHashSet`1";
    private const string ImmutableSortedSetMetadataName = "System.Collections.Immutable.ImmutableSortedSet`1";
    private const string ImmutableDictionaryMetadataName = "System.Collections.Immutable.ImmutableDictionary`2";
    private const string ImmutableSortedDictionaryMetadataName = "System.Collections.Immutable.ImmutableSortedDictionary`2";
    private const string ImmutableQueueMetadataName = "System.Collections.Immutable.ImmutableQueue`1";
    private const string ImmutableStackMetadataName = "System.Collections.Immutable.ImmutableStack`1";
    private const string ReadOnlyDictionaryMetadataName = "System.Collections.ObjectModel.ReadOnlyDictionary`2";
    private const string ReadOnlyObservableCollectionMetadataName = "System.Collections.ObjectModel.ReadOnlyObservableCollection`1";
    private const string ReadOnlySetMetadataName = "System.Collections.ObjectModel.ReadOnlySet`1";
    private const string FrozenSetMetadataName = "System.Collections.Frozen.FrozenSet`1";
    private const string FrozenDictionaryMetadataName = "System.Collections.Frozen.FrozenDictionary`2";
    private const string ConcurrentBagMetadataName = "System.Collections.Concurrent.ConcurrentBag`1";
    private const string ConcurrentDictionaryMetadataName = "System.Collections.Concurrent.ConcurrentDictionary`2";
    private const string ConcurrentQueueMetadataName = "System.Collections.Concurrent.ConcurrentQueue`1";
    private const string ConcurrentStackMetadataName = "System.Collections.Concurrent.ConcurrentStack`1";
    private const string DictionaryMetadataName = "System.Collections.Generic.Dictionary`2";
    private const string HashSetMetadataName = "System.Collections.Generic.HashSet`1";
    private const string LinkedListMetadataName = "System.Collections.Generic.LinkedList`1";
    private const string QueueMetadataName = "System.Collections.Generic.Queue`1";
    private const string SortedDictionaryMetadataName = "System.Collections.Generic.SortedDictionary`2";
    private const string SortedListMetadataName = "System.Collections.Generic.SortedList`2";
    private const string SortedSetMetadataName = "System.Collections.Generic.SortedSet`1";
    private const string StackMetadataName = "System.Collections.Generic.Stack`1";
    private const string CollectionMetadataName = "System.Collections.ObjectModel.Collection`1";
    private const string ObservableCollectionMetadataName = "System.Collections.ObjectModel.ObservableCollection`1";
    private const string NonGenericEnumerableMetadataName = "System.Collections.IEnumerable";
    private const string GenericEnumerableMetadataName = "System.Collections.Generic.IEnumerable`1";
    private const string IAsyncEnumerableMetadataName = "System.Collections.Generic.IAsyncEnumerable`1";
    private const string IReadOnlyCollectionMetadataName = "System.Collections.Generic.IReadOnlyCollection`1";
    private const string IReadOnlyListMetadataName = "System.Collections.Generic.IReadOnlyList`1";
    private const string IReadOnlyDictionaryMetadataName = "System.Collections.Generic.IReadOnlyDictionary`2";
    private const string IReadOnlySetMetadataName = "System.Collections.Generic.IReadOnlySet`1";
    private const string IImmutableListMetadataName = "System.Collections.Immutable.IImmutableList`1";
    private const string IImmutableSetMetadataName = "System.Collections.Immutable.IImmutableSet`1";
    private const string IImmutableDictionaryMetadataName = "System.Collections.Immutable.IImmutableDictionary`2";
    private const string IImmutableQueueMetadataName = "System.Collections.Immutable.IImmutableQueue`1";
    private const string IImmutableStackMetadataName = "System.Collections.Immutable.IImmutableStack`1";
    private const string AggregateRootMetadataName = "PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot";
    private const string EntityMetadataName = "PANiXiDA.Core.Domain.Entities.IEntity";
    private const string KeyValuePairMetadataName = "System.Collections.Generic.KeyValuePair`2";
    private const string KeyValuePairFactoryMetadataName = "System.Collections.Generic.KeyValuePair";
    private const string FrozenSetFactoryMetadataName = "System.Collections.Frozen.FrozenSet";
    private const string FrozenDictionaryFactoryMetadataName = "System.Collections.Frozen.FrozenDictionary";
    private const string ImmutableArrayExtensionsMetadataName = "System.Linq.ImmutableArrayExtensions";
    private const string ReadOnlySpanMetadataName = "System.ReadOnlySpan`1";
    private const string ReadOnlyMemoryMetadataName = "System.ReadOnlyMemory`1";
    private const string SpanMetadataName = "System.Span`1";
    private const string MemoryMetadataName = "System.Memory`1";
    private const string GenericTaskMetadataName = "System.Threading.Tasks.Task`1";
    private const string GenericValueTaskMetadataName = "System.Threading.Tasks.ValueTask`1";
    private const string TaskMetadataName = "System.Threading.Tasks.Task";
    private const string ValueTaskMetadataName = "System.Threading.Tasks.ValueTask";
    private const string TupleMetadataName = "System.Tuple";
    private const string ComparerMetadataName = "System.Collections.Generic.Comparer`1";
    private const string EqualityComparerMetadataName = "System.Collections.Generic.EqualityComparer`1";
    private const string IEquatableMetadataName = "System.IEquatable`1";
    private const string StringComparerMetadataName = "System.StringComparer";
    private const string EnumerableMetadataName = "System.Linq.Enumerable";
    private const string MemoryExtensionsMetadataName = "System.MemoryExtensions";
    private const string ToFrozenSetMethodName = "ToFrozenSet";
    private const string OrderMethodName = "Order";
    private const string OrderDescendingMethodName = "OrderDescending";

    private static readonly HashSet<string> ImmutableCopyMethods = new(StringComparer.Ordinal)
    {
        nameof(ImmutableArray.ToImmutableArray), nameof(ImmutableList.ToImmutableList), nameof(ImmutableHashSet.ToImmutableHashSet),
        nameof(ImmutableSortedSet.ToImmutableSortedSet), nameof(ImmutableDictionary.ToImmutableDictionary),
        nameof(ImmutableSortedDictionary.ToImmutableSortedDictionary), ToFrozenSetMethodName, CollectionMethodNames.ToFrozenDictionary
    };

    private static readonly HashSet<string> EnumerableElementMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.First), nameof(Enumerable.FirstOrDefault), nameof(Enumerable.Last), nameof(Enumerable.LastOrDefault),
        nameof(Enumerable.Single), nameof(Enumerable.SingleOrDefault), nameof(Enumerable.ElementAt), nameof(Enumerable.ElementAtOrDefault)
    };

    private static readonly HashSet<string> EnumerableElementPreservingMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.AsEnumerable), nameof(Enumerable.Cast), nameof(Enumerable.Distinct), CollectionMethodNames.DistinctBy,
        nameof(Enumerable.Reverse), OrderMethodName, OrderDescendingMethodName,
        nameof(Enumerable.OrderBy), nameof(Enumerable.OrderByDescending), nameof(Enumerable.ThenBy), nameof(Enumerable.ThenByDescending)
    };

    private static readonly HashSet<string> EnumerableSelectionMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.Skip), nameof(Enumerable.Take), CollectionMethodNames.SkipLast, CollectionMethodNames.TakeLast, nameof(Enumerable.OfType)
    };

    private static readonly HashSet<string> EnumerableElementAdditionMethods = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.Append), nameof(Enumerable.Prepend), nameof(Enumerable.Concat), nameof(Enumerable.DefaultIfEmpty)
    };

    private static readonly string[] ImmutableCollectionNames =
    [
        ImmutableArrayMetadataName,
        ImmutableListMetadataName,
        ImmutableHashSetMetadataName,
        ImmutableSortedSetMetadataName,
        ImmutableDictionaryMetadataName,
        ImmutableSortedDictionaryMetadataName,
        ImmutableQueueMetadataName,
        ImmutableStackMetadataName
    ];

    private static readonly string[] ImmutableFactoryNames =
        [.. ImmutableCollectionNames.Select(name => name.Substring(0, name.IndexOf('`')))];

    private static readonly string[] ReadOnlyWrapperNames =
    [
        TypeMetadataNames.ReadOnlyCollection,
        ReadOnlyDictionaryMetadataName,
        ReadOnlyObservableCollectionMetadataName,
        ReadOnlySetMetadataName
    ];

    private static readonly string[] ProtectedCollectionNames =
    [
        FrozenSetMetadataName,
        FrozenDictionaryMetadataName,
        .. ImmutableCollectionNames
    ];

    private static readonly string[] ElementRetainingCollectionNames =
    [
        ConcurrentBagMetadataName,
        ConcurrentDictionaryMetadataName,
        ConcurrentQueueMetadataName,
        ConcurrentStackMetadataName,
        DictionaryMetadataName,
        HashSetMetadataName,
        LinkedListMetadataName,
        TypeMetadataNames.List,
        QueueMetadataName,
        SortedDictionaryMetadataName,
        SortedListMetadataName,
        SortedSetMetadataName,
        StackMetadataName,
        CollectionMetadataName,
        ObservableCollectionMetadataName
    ];

    private static readonly string[] ReadOnlyInterfaceNames =
    [
        NonGenericEnumerableMetadataName,
        GenericEnumerableMetadataName,
        IAsyncEnumerableMetadataName,
        IReadOnlyCollectionMetadataName,
        IReadOnlyListMetadataName,
        IReadOnlyDictionaryMetadataName,
        IReadOnlySetMetadataName,
        IImmutableListMetadataName,
        IImmutableSetMetadataName,
        IImmutableDictionaryMetadataName,
        IImmutableQueueMetadataName,
        IImmutableStackMetadataName
    ];

    private readonly INamedTypeSymbol? aggregateRoot =
        compilation.GetTypeByMetadataName(AggregateRootMetadataName);
    private readonly INamedTypeSymbol? entity =
        compilation.GetTypeByMetadataName(EntityMetadataName);
    private readonly INamedTypeSymbol? enumeration =
        compilation.GetTypeByMetadataName(TypeMetadataNames.Enumeration);
    private readonly INamedTypeSymbol? identifier =
        compilation.GetTypeByMetadataName(TypeMetadataNames.StronglyTypedId);
    private readonly INamedTypeSymbol? valueObject =
        compilation.GetTypeByMetadataName(TypeMetadataNames.ValueObject);
    private readonly INamedTypeSymbol? enumerable = compilation.GetSpecialType(SpecialType.System_Collections_IEnumerable);
    private readonly INamedTypeSymbol? genericEnumerable =
        compilation.GetSpecialType(SpecialType.System_Collections_Generic_IEnumerable_T);
    private readonly INamedTypeSymbol? asyncEnumerable =
        compilation.GetTypeByMetadataName(IAsyncEnumerableMetadataName);
    private readonly INamedTypeSymbol? keyValuePair = compilation.GetTypeByMetadataName(KeyValuePairMetadataName);
    private readonly INamedTypeSymbol? keyValuePairFactory = compilation.GetTypeByMetadataName(KeyValuePairFactoryMetadataName);
    private readonly HashSet<ISymbol> protectedCollections = ResolveTypes(compilation, ProtectedCollectionNames);
    private readonly HashSet<ISymbol> readOnlyWrappers = ResolveTypes(compilation, ReadOnlyWrapperNames);
    private readonly HashSet<ISymbol> elementRetainingCollections = ResolveTypes(compilation, ElementRetainingCollectionNames);
    private readonly HashSet<ISymbol> immutableCollections = ResolveTypes(compilation, ImmutableCollectionNames);
    private readonly HashSet<ISymbol> immutableFactories = ResolveTypes(compilation, ImmutableFactoryNames);
    private readonly HashSet<ISymbol> protectedCopyFactories = ResolveTypes(compilation,
        [.. ImmutableFactoryNames, FrozenSetFactoryMetadataName, FrozenDictionaryFactoryMetadataName, ImmutableArrayExtensionsMetadataName]);
    private readonly HashSet<ISymbol> readOnlyInterfaces = ResolveTypes(compilation, ReadOnlyInterfaceNames);
    private readonly HashSet<ISymbol> readOnlyViews = ResolveTypes(compilation, [ReadOnlySpanMetadataName, ReadOnlyMemoryMetadataName]);
    private readonly HashSet<ISymbol> mutableViews = ResolveTypes(compilation, [SpanMetadataName, MemoryMetadataName]);
    private readonly HashSet<ISymbol> taskTypes = ResolveTypes(compilation, [GenericTaskMetadataName, GenericValueTaskMetadataName]);
    private readonly HashSet<ISymbol> taskFactoryTypes = ResolveTypes(compilation, [TaskMetadataName, ValueTaskMetadataName]);
    private readonly INamedTypeSymbol? valueTaskType = compilation.GetTypeByMetadataName(GenericValueTaskMetadataName);
    private readonly INamedTypeSymbol? tupleFactory = compilation.GetTypeByMetadataName(TupleMetadataName);
    private readonly HashSet<ISymbol> referenceTupleTypes = ResolveTypes(compilation,
        Enumerable.Range(1, 8).Select(arity => $"{TupleMetadataName}`{arity}"));
    private readonly HashSet<ISymbol> comparerTypes = ResolveTypes(compilation,
        [ComparerMetadataName, EqualityComparerMetadataName]);
    private readonly INamedTypeSymbol? equatableType = compilation.GetTypeByMetadataName(IEquatableMetadataName);
    private readonly INamedTypeSymbol? stringComparerType = compilation.GetTypeByMetadataName(StringComparerMetadataName);
    private readonly INamedTypeSymbol? listType = compilation.GetTypeByMetadataName(TypeMetadataNames.List);
    private readonly HashSet<ISymbol> indexedConstructorTypes = ResolveTypes(compilation,
        [TypeMetadataNames.List, TypeMetadataNames.ReadOnlyCollection,
            ReadOnlyObservableCollectionMetadataName]);
    private readonly INamedTypeSymbol? enumerableMethods = compilation.GetTypeByMetadataName(EnumerableMetadataName);
    private readonly INamedTypeSymbol? immutableArrayMethods = compilation.GetTypeByMetadataName(ImmutableArrayExtensionsMetadataName);
    private readonly INamedTypeSymbol? memoryExtensions = compilation.GetTypeByMetadataName(MemoryExtensionsMetadataName);

    private static bool Matches(ITypeSymbol type, INamedTypeSymbol? expected)
    {
        return SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, expected);
    }

    private static HashSet<ISymbol> ResolveTypes(Compilation compilation, IEnumerable<string> names)
    {
        return new HashSet<ISymbol>(names.Select(compilation.GetTypeByMetadataName).OfType<ISymbol>(), SymbolEqualityComparer.Default);
    }
}
