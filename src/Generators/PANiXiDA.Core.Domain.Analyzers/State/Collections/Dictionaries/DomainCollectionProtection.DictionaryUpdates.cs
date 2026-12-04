using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const string ValueComparerParameterName = "valueComparer";

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryUpdate(
        IInvocationOperation invocation, IOperation instance)
    {
        if (invocation.TargetMethod.Name == nameof(ImmutableDictionary<,>.Clear))
        {
            var defaultComparer = ReadDictionaryEntries(instance)?.DefaultComparer == true
                || ReadDictionaryProjection(instance)?.MatchesKeys == true;
            return ([], defaultComparer);
        }

        if (invocation.TargetMethod.Name is nameof(ImmutableDictionary<,>.Add) or SetItem && invocation.Arguments.Length == 2
            && ReadDictionaryEntries(instance) is { } known)
        {
            var singleUpdate = ReadDictionaryReplacementCandidates(invocation,
                [new DictionaryEntry(GetArgument(invocation, 0), GetArgument(invocation, 1))], known.DefaultComparer, known.Entries);
            ApplyDictionaryUpdates(known.Entries, singleUpdate,
                add: invocation.TargetMethod.Name == nameof(ImmutableDictionary<,>.Add), known.DefaultComparer);
            return known;
        }

        if (invocation.TargetMethod.Name is AddRange or SetItems && invocation.Arguments.Length == 1
            && ReadDictionaryEntries(instance) is { } originalEntries
            && ReadDictionaryCopySource(invocation.Arguments[0].Value, out var updateKeysKnown) is { } updates)
        {
            var replacements = ReadDictionaryReplacementCandidates(invocation, updates, originalEntries.DefaultComparer, originalEntries.Entries);
            ApplyDictionaryUpdates(originalEntries.Entries, replacements,
                add: invocation.TargetMethod.Name == AddRange, originalEntries.DefaultComparer);
            return (originalEntries.Entries, originalEntries.DefaultComparer && updateKeysKnown);
        }

        if (invocation.TargetMethod.Name == nameof(ImmutableDictionary<,>.WithComparers))
        {
            return ReadDictionaryComparerUpdate(invocation, instance);
        }

        if (invocation.TargetMethod.Name is Remove or RemoveRange && ReadDictionaryEntries(instance) is { } beforeRemoval)
        {
            RemoveKnownDictionaryKeys(invocation, beforeRemoval.Entries, beforeRemoval.DefaultComparer);
            return beforeRemoval;
        }

        return null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryComparerUpdate(IInvocationOperation invocation,
        IOperation instance)
    {
        var defaultComparer = invocation.TargetMethod.ContainingType.Name == nameof(ImmutableDictionary<,>) && UsesDefaultKeyEquality(invocation);
        if (defaultComparer && ReadDictionaryEntries(instance) is { DefaultComparer: true } known)
        {
            return known;
        }

        return ReadDictionaryCopySource(instance, out var keysKnown) is { } entries ? (entries, keysKnown && defaultComparer) : null;
    }

    private List<DictionaryEntry> ReadDictionaryReplacementCandidates(IInvocationOperation update, List<DictionaryEntry> entries,
        bool matchesKeys, List<DictionaryEntry>? existing = null)
    {
        if (update.TargetMethod.Name is not (SetItem or SetItems))
        {
            return entries;
        }

        var customComparer = MayRetainDictionaryValue(update.Instance!);
        var valueType = UnwrapNullableType(update.TargetMethod.ContainingType.TypeArguments[1]);
        var usesTypedEquality = types.UsesTypedValueEquality(valueType);
        var earlier = existing is null ? [] : ReadRetainedDictionaryEntries(existing, matchesKeys).ToList();
        var replacements = new List<DictionaryEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var retain = customComparer || (ReadBoundConstant(entry.Value, ReadProjectionConstant) is not { Value: null }
                && (usesTypedEquality || EarlierDictionaryValueMayCompareEqual(earlier, entry.Key, matchesKeys)
                    || (existing is null && ProjectedDictionaryValueMayCompareEqual(update.Instance!, entry.Key, matchesKeys))));
            replacements.Add(retain ? new DictionaryEntry(entry.Key, entry.Value, replacesEarlierValue: false, entry.KeyMayBeAbsent) : entry);
            earlier.Add(entry);
        }

        return replacements;
    }

    private bool EarlierDictionaryValueMayCompareEqual(IEnumerable<DictionaryEntry> earlier, IOperation key, bool matchesKeys,
        HashSet<BoundConstant>? removed = null)
    {
        var requested = matchesKeys ? ReadBoundConstant(key, ReadProjectionConstant) : null;
        return earlier.Any(entry => HasOverriddenValueEquality(entry.Value)
            && MatchesEarlierDictionaryKey(entry.Key, requested, removed ?? NoExcludedDictionaryKeys));
    }

    private bool MatchesEarlierDictionaryKey(IOperation key, BoundConstant? requested, HashSet<BoundConstant> removed)
    {
        return ReadBoundConstant(key, ReadProjectionConstant) is not { } previous
            || (!removed.Contains(previous) && (requested is null || requested.Value.Equals(previous)));
    }

    private bool HasOverriddenValueEquality(IOperation value)
    {
        var visitedInitializers = new HashSet<IOperation>();
        return ReadValueAlternatives(value, ReadProjectionConstant).Any(HasRuntimeEqualityOverride);

        bool HasRuntimeEqualityOverride(IOperation candidate)
        {
            var resolved = ResolveProjectionValue(candidate);
            var initializer = ResolveStableMethodLocal(resolved);
            return initializer == resolved
                ? HasOverriddenValueEquality(resolved.Type as INamedTypeSymbol)
                : visitedInitializers.Add(initializer) && ReadValueAlternatives(initializer, ReadProjectionConstant).Any(HasRuntimeEqualityOverride);
        }
    }

    private static bool HasOverriddenValueEquality(INamedTypeSymbol? type)
    {
        for (var current = type; current is { SpecialType: SpecialType.None }; current = current.BaseType)
        {
            if (current.GetMembers(nameof(Equals)).OfType<IMethodSymbol>().Any(OverridesObjectEquals))
            {
                return true;
            }
        }

        return false;
    }

    private static bool OverridesObjectEquals(IMethodSymbol method)
    {
        while (method.OverriddenMethod is { } overridden)
        {
            method = overridden;
        }

        return method.ContainingType.SpecialType == SpecialType.System_Object;
    }

    private bool MayRetainDictionaryValue(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source is not IInvocationOperation invocation)
        {
            return !IsFrameworkEmpty(source, (INamedTypeSymbol)source.Type!);
        }

        if (invocation.Arguments.FirstOrDefault(argument => argument.Parameter!.Name == ValueComparerParameterName) is { } comparer)
        {
            return !UsesDefaultComparer(comparer.Value);
        }

        if (ReadBuilderSource(invocation) is { } original)
        {
            return MayRetainDictionaryValue(original);
        }

        return invocation.Instance is { } previous && types.IsImmutableCollectionType(invocation.TargetMethod.ContainingType)
            ? MayRetainDictionaryValue(previous)
            : !types.IsDictionaryProjection(invocation.TargetMethod) && !types.IsImmutableCollectionCopy(invocation.TargetMethod);
    }

    private void ApplyDictionaryUpdates(List<DictionaryEntry> entries,
        List<DictionaryEntry> updates, bool add, bool defaultComparer)
    {
        if (!add)
        {
            entries.AddRange(updates);
            return;
        }

        if (defaultComparer)
        {
            var keys = new HashSet<BoundConstant>(entries.Where(entry => !entry.KeyMayBeAbsent)
                .Select(entry => ReadBoundConstant(entry.Key, ReadProjectionConstant))
                .OfType<BoundConstant>());
            RemoveShadowedDictionaryEntries(updates, keys);
        }

        var position = entries.FindLastIndex(entry => entry.KeyMayBeAbsent) + 1;
        if (position != 0)
        {
            updates = [.. updates.Select(entry => new DictionaryEntry(entry.Key, entry.Value, replacesEarlierValue: false, entry.KeyMayBeAbsent))];
        }

        updates.Reverse();
        entries.InsertRange(position, updates);
    }

    private void RemoveShadowedDictionaryEntries(List<DictionaryEntry> entries, HashSet<BoundConstant> existingKeys)
    {
        entries.RemoveAll(entry => ReadBoundConstant(entry.Key, ReadProjectionConstant) is { } key && existingKeys.Contains(key));
    }

    private void RemoveKnownDictionaryKeys(IInvocationOperation invocation, List<DictionaryEntry> entries,
        bool defaultComparer)
    {
        var (keys, complete) = ReadRemovedDictionaryKeys(invocation);
        if (defaultComparer)
        {
            RemoveShadowedDictionaryEntries(entries, keys);
        }

        if (!complete || (!defaultComparer && keys.Count != 0))
        {
            MarkPotentialDictionaryRemovals(entries);
        }
    }

    private static void MarkPotentialDictionaryRemovals(List<DictionaryEntry> entries)
    {
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            entries[index] = new DictionaryEntry(entry.Key, entry.Value, entry.ReplacesEarlierValue, keyMayBeAbsent: true);
        }
    }

    private (HashSet<BoundConstant> Keys, bool Complete) ReadRemovedDictionaryKeys(IInvocationOperation invocation)
    {
        var argument = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == Remove)
        {
            return ReadBoundConstant(argument, ReadProjectionConstant) is { } key ? ([key], true) : ([], false);
        }

        if (ReadIndexedSequenceSnapshot(argument) is not { TracksContents: true } snapshot)
        {
            return ([], false);
        }

        var keys = snapshot.Elements.Select((element, index) => ReadGuaranteedIndexedConstant(index, element, snapshot.Stages)).ToArray();
        return (new HashSet<BoundConstant>(keys.OfType<BoundConstant>()), keys.All(key => key.HasValue));
    }
}
