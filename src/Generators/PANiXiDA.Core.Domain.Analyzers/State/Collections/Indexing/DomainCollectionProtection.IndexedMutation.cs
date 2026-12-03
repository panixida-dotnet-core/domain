using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class IndexedMutation(ImmutableArray<IOperation> indices, IOperation value, DomainCollectionProtection analysis,
        bool replacesPreviousValue, long? sequenceIndex)
    {
        public ImmutableArray<IOperation> Indices { get; } = indices;

        public bool ReplacesPreviousValue { get; } = replacesPreviousValue;

        public long? SequenceIndex { get; } = sequenceIndex;

        public IOperation Value { get; } = value;

        public DomainCollectionProtection Analysis { get; } = analysis;
    }
}
