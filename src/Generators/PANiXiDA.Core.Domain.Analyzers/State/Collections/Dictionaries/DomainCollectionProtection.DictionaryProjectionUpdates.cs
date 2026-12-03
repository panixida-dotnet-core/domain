using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private DictionaryProjection ReadProjectedDictionaryUpdates(IInvocationOperation invocation, List<IInvocationOperation> updates, bool matchesKeys)
    {
        var changes = ReadProjectedDictionaryChanges(updates, ref matchesKeys);
        var excluded = new HashSet<BoundConstant>();
        var retained = new List<(bool Adds, List<DictionaryEntry>? Entries)>();
        foreach (var (update, entries) in changes)
        {
            if (entries is null)
            {
                RetainProjectedDictionaryRemoval(update, matchesKeys, excluded, retained);
                continue;
            }

            var adds = update.TargetMethod.Name is nameof(ImmutableDictionary<,>.Add) or AddRange;
            var candidates = Enumerable.Reverse(entries).Where(entry => !matchesKeys || RetainDictionaryUpdate(entry, adds, excluded)).Reverse();
            retained.Add((adds, [.. candidates]));
        }

        var originalKeys = matchesKeys && retained.Any(update => update.Adds)
            ? ReadGuaranteedDictionaryKeys(invocation, excluded) : [];
        var added = new List<DictionaryEntry>();
        foreach (var (adds, entries) in Enumerable.Reverse(retained))
        {
            if (entries is null)
            {
                originalKeys.Clear();
                MarkPotentialDictionaryRemovals(added);
                continue;
            }

            if (adds)
            {
                RemoveShadowedDictionaryEntries(entries, originalKeys);
            }

            ApplyDictionaryUpdates(added, entries, adds, matchesKeys);
        }

        return new DictionaryProjection(invocation, matchesKeys, excluded, added);
    }

    private void RetainProjectedDictionaryRemoval(IInvocationOperation update, bool matchesKeys, HashSet<BoundConstant> excluded,
        List<(bool Adds, List<DictionaryEntry>? Entries)> retained)
    {
        if (!matchesKeys)
        {
            return;
        }

        var (keys, complete) = ReadRemovedDictionaryKeys(update);
        excluded.UnionWith(keys);
        if (!complete)
        {
            retained.Add((false, null));
        }
    }

    private HashSet<BoundConstant> ReadGuaranteedDictionaryKeys(IInvocationOperation invocation, HashSet<BoundConstant> excluded)
    {
        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        if (keySelector is null || ReadGuaranteedDictionaryInputs(GetArgument(invocation, 0)) is not { } inputs)
        {
            return [];
        }

        var keys = new HashSet<BoundConstant>();
        foreach (var input in inputs)
        {
            var projected = BindProjection(keySelector, input);
            var choices = projected.ReadProjectionValues(keySelector).Take(2).ToArray();
            if (choices.Length == 1 && ReadBoundConstant(choices[0], projected.ReadProjectionConstant) is { } key
                && !excluded.Contains(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    private List<ProjectionInput>? ReadGuaranteedDictionaryInputs(IOperation source)
    {
        if (!IsStableDictionarySequence(ResolveProjectionValue(source)))
        {
            return null;
        }

        var canUseSource = ReadProjectedIndexedSnapshot(source) is { } snapshot
            ? snapshot.TracksContents && snapshot.Stages.Length == 0
            : projectedInputs.Count == 0 || !source.DescendantsAndSelf().OfType<IParameterReferenceOperation>().Any(IsBoundCollection);
        return canUseSource ? ReadSequenceInputs(source, requireExact: true) : null;
    }

    private bool IsStableDictionarySequence(IOperation source)
    {
        return source is IArrayCreationOperation || GetCollectionExpression(source) is not null
            || source is IObjectCreationOperation creation && types.IsListType(creation.Constructor!.ContainingType)
                && creation.Arguments.All(argument => argument.Parameter!.Type.SpecialType == SpecialType.System_Int32);
    }

    private bool IsBoundCollection(IParameterReferenceOperation reference)
    {
        return projectedInputs.ContainsKey(reference.Parameter) && ResolveProjectionValue(reference).Type is { } type
            && types.IsCollection(type);
    }

    private bool RetainDictionaryUpdate(DictionaryEntry entry, bool adds, HashSet<BoundConstant> excluded)
    {
        if (ReadBoundConstant(entry.Key, ReadProjectionConstant) is not { } key)
        {
            return true;
        }

        return !adds && entry.ReplacesEarlierValue ? excluded.Add(key) : !excluded.Contains(key);
    }

    private List<(IInvocationOperation Update, List<DictionaryEntry>? Entries)> ReadProjectedDictionaryChanges(
        List<IInvocationOperation> updates, ref bool matchesKeys)
    {
        var changes = new List<(IInvocationOperation Update, List<DictionaryEntry>? Entries)>();
        foreach (var update in updates)
        {
            if (update.TargetMethod.Name is Remove or RemoveRange)
            {
                changes.Add((update, null));
                continue;
            }

            var entries = ReadProjectedAddedEntries(update, out var keysKnown);
            matchesKeys &= keysKnown;
            if (entries is not null)
            {
                changes.Add((update, ReadDictionaryReplacementCandidates(update, entries, matchesKeys)));
            }
        }

        return changes;
    }

    private List<DictionaryEntry>? ReadProjectedAddedEntries(IInvocationOperation update, out bool keysKnown)
    {
        keysKnown = true;
        return update.TargetMethod.Name is AddRange or SetItems ? ReadDictionaryCopySource(GetArgument(update, 0), out keysKnown)
            : [new DictionaryEntry(GetArgument(update, 0), GetArgument(update, 1))];
    }

    private bool ProjectedDictionaryValueMayCompareEqual(IOperation source, IOperation key, bool matchesKeys)
    {
        var removed = new HashSet<BoundConstant>();
        var requested = matchesKeys ? ReadBoundConstant(key, ReadProjectionConstant) : null;
        var invocation = (IInvocationOperation)ResolveProjectionValue(source);
        while (!types.IsDictionaryProjection(invocation.TargetMethod))
        {
            switch (invocation.TargetMethod.Name)
            {
                case Remove or RemoveRange when matchesKeys:
                    removed.UnionWith(ReadRemovedDictionaryKeys(invocation).Keys);
                    if (requested is { } known && removed.Contains(known))
                    {
                        return false;
                    }

                    break;
                case nameof(ImmutableDictionary<,>.Add) or AddRange or SetItem or SetItems:
                    if (ReadProjectedAddedEntries(invocation, out var keysKnown) is { } entries
                        && EarlierDictionaryValueMayCompareEqual(entries, key, matchesKeys && keysKnown, removed))
                    {
                        return true;
                    }

                    break;
            }

            invocation = (IInvocationOperation)ResolveProjectionValue(invocation.Instance!);
        }

        return MaterializedValueMayCompareEqual(invocation, key, removed);
    }

    private bool MaterializedValueMayCompareEqual(IInvocationOperation invocation, IOperation key, HashSet<BoundConstant> removed)
    {
        var source = GetArgument(invocation, 0);
        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        var matches = CreateDictionaryKeyFilter(invocation, keySelector, key, removed);
        var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == ElementSelectorParameterName);
        var inputs = ReadDictionaryProjectionInputs(invocation, source, keySelector);
        var valueSelector = argument is null ? null : ReadProjectionSelector(argument.Value);
        return ExposesForProjectionInputs(source, inputs, input => matches(input) && InputMayCompareEqual(input));

        bool InputMayCompareEqual(ProjectionInput input)
        {
            if (valueSelector is not null)
            {
                var projected = BindProjection(valueSelector, input);
                return projected.ReadProjectionValues(valueSelector).Any(projected.HasOverriddenValueEquality);
            }

            var analysis = new DomainCollectionProtection(types, input.Bindings, activeIndexedAssignments);
            return input.PossibleValue is { } value && analysis.HasOverriddenValueEquality(value);
        }
    }
}
