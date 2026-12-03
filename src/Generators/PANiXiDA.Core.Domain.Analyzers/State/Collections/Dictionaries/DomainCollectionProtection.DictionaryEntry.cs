using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private readonly struct DictionaryEntry(IOperation key, IOperation value, bool replacesEarlierValue = true, bool keyMayBeAbsent = false)
    {
        public IOperation Key { get; } = key;

        public IOperation Value { get; } = value;

        public bool ReplacesEarlierValue { get; } = replacesEarlierValue;

        public bool KeyMayBeAbsent { get; } = keyMayBeAbsent;
    }
}
