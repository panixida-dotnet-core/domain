using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class ProjectionInput(Func<bool> exposesCollection, Func<ITypeSymbol, bool> exposesFilteredCollection,
        IOperation? value = null, bool exact = true, ImmutableDictionary<ISymbol, ProjectionInput>? bindings = null,
        ImmutableArray<ImmutableArray<IndexedMutation>> indexedMutations = default, Func<ITypeSymbol, bool>? exposesErasedTuple = null)
    {
        public IOperation? Value => exact ? value : null;

        public IOperation? PossibleValue => value;

        public bool IsExact => exact;

        public ImmutableDictionary<ISymbol, ProjectionInput> Bindings { get; } = bindings ?? NoProjectionInputs;

        public ImmutableArray<ImmutableArray<IndexedMutation>> IndexedMutations { get; } = indexedMutations.IsDefault ? [] : indexedMutations;

        public bool ExposesCollection(ITypeSymbol? filterType = null) => filterType is null
            ? exposesCollection() : exposesFilteredCollection(filterType);

        public bool ExposesErasedTuple(ITypeSymbol type) => exposesErasedTuple!(type);

        public ProjectionInput WithoutExactValue() =>
            new(exposesCollection, exposesFilteredCollection, value, exact: false, Bindings, IndexedMutations, exposesErasedTuple);

        public ProjectionInput WithIndexedMutations(ImmutableArray<IndexedMutation> mutations) =>
            new(exposesCollection, exposesFilteredCollection, value, exact, Bindings, IndexedMutations.Add(mutations), exposesErasedTuple);
    }
}
