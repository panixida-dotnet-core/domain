using System.Collections.Immutable;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class ImmutableSetComparer<T> : IEqualityComparer<ImmutableHashSet<T>> where T : notnull
    {
        public bool Equals(ImmutableHashSet<T>? first, ImmutableHashSet<T>? second) => first!.SetEquals(second!);

        public int GetHashCode(ImmutableHashSet<T> values)
        {
            var hash = values.Count;
            foreach (var value in values)
            {
                hash ^= values.KeyComparer.GetHashCode(value);
            }

            return hash;
        }
    }
}
