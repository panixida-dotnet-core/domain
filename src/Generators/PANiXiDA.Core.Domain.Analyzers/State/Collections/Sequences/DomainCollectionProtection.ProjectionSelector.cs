using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class ProjectionSelector(IAnonymousFunctionOperation operation, ImmutableArray<ISymbol> writtenVariables)
    {
        public IAnonymousFunctionOperation Operation { get; } = operation;

        public ImmutableArray<ISymbol> WrittenVariables { get; } = writtenVariables;
    }
}
