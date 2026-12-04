using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class TupleSnapshots
    {
        private Dictionary<ImmutableHashSet<IOperation>, int>? writeContexts;

        public Dictionary<IOperation, TupleSelectorFlow> Flows { get; } = [];

        public Dictionary<ILocalReferenceOperation, IOperation[]> AliasBindings { get; } = [];

        public Dictionary<(IOperation Read, ISymbol Storage, string Path, ImmutableDictionary<ISymbol, ProjectionInput> Bindings,
            int WriteContext), TuplePayload[]> Payloads
        { get; } = [];

        public int GetWriteContext(ImmutableHashSet<IOperation> assignments)
        {
            writeContexts ??= new(new ImmutableSetComparer<IOperation>());
            if (!writeContexts.TryGetValue(assignments, out var context))
            {
                context = writeContexts.Count + 1;
                writeContexts.Add(assignments, context);
            }

            return context;
        }
    }
}
