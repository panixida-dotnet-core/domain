using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class DictionaryProjection(IInvocationOperation invocation, bool matchesKeys, HashSet<BoundConstant> excludedKeys,
        List<DictionaryEntry> addedEntries)
    {
        public IInvocationOperation Invocation { get; } = invocation;

        public bool MatchesKeys { get; } = matchesKeys;

        public HashSet<BoundConstant> ExcludedKeys { get; } = excludedKeys;

        public List<DictionaryEntry> AddedEntries { get; } = addedEntries;
    }
}
