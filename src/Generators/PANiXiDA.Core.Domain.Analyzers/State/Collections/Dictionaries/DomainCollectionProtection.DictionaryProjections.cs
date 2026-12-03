using Microsoft.CodeAnalysis;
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

    private bool? ExposesProjectedDictionaryView(IPropertyReferenceOperation property, ITypeSymbol? filterType = null)
    {
        var name = property.Property.Name;
        if (name is not ("Keys" or "Values") || property.Instance is not { } receiver)
        {
            return null;
        }

        var (source, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(receiver));
        return unknownContents && IsDictionaryType(property.Property.ContainingType)
            ? ExposesUnknownDictionaryView(property, filterType)
            : ExposesProjectedDictionary(source, keys: name == "Keys", filterType);
    }

    private bool ExposesUnknownDictionaryView(IPropertyReferenceOperation property, ITypeSymbol? filterType)
    {
        return (filterType is null || CanContainFilteredCollection(filterType)) && types.GetCollectionElements(property.Type)
            .Any(element => types.HasErasedType(element) || ExposesOpaqueProjection(property, element, filterType));
    }

    private bool? ExposesProjectedDictionary(IOperation receiver, bool keys, ITypeSymbol? filterType = null, IOperation? selectedKey = null)
    {
        if (ReadDictionaryProjection(receiver) is not { } projection)
        {
            return null;
        }

        var lookupKey = projection.MatchesKeys ? selectedKey : null;
        return ExposesAddedDictionaryEntries(projection, keys, filterType, selectedKey)
            || ExposesDictionaryProjection(projection.Invocation, keys, filterType, lookupKey, projection.ExcludedKeys);
    }

    private bool ExposesAddedDictionaryEntries(DictionaryProjection projection, bool keys, ITypeSymbol? filterType, IOperation? lookupKey)
    {
        if (lookupKey is not null)
        {
            return ExposesDictionaryValue(projection.AddedEntries, projection.MatchesKeys, lookupKey);
        }

        return ReadRetainedDictionaryEntries(projection.AddedEntries, projection.MatchesKeys)
            .Select(entry => keys ? entry.Key : entry.Value).Any(value => filterType is null
            ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType));
    }

    private DictionaryProjection? ReadDictionaryProjection(IOperation receiver)
    {
        var matchesKeys = true;
        var updates = new List<IInvocationOperation>();
        var source = ResolveProjectionValue(receiver);
        while (source is IInvocationOperation { Instance: { } previous } update
            && types.IsImmutableCollectionType(update.TargetMethod.ContainingType))
        {
            switch (update.TargetMethod.Name)
            {
                case "WithComparers":
                    matchesKeys &= update.TargetMethod.ContainingType.Name == "ImmutableDictionary" && UsesDefaultKeyEquality(update);
                    break;
                case Remove or RemoveRange or "Add" or AddRange or SetItem or SetItems:
                    updates.Add(update);
                    break;
                default:
                    return null;
            }

            source = ResolveProjectionValue(previous);
        }

        return source is IInvocationOperation invocation && types.IsDictionaryProjection(invocation.TargetMethod)
            ? ReadProjectedDictionaryUpdates(invocation, updates, matchesKeys && UsesDefaultKeyEquality(invocation)) : null;
    }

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

            var adds = update.TargetMethod.Name is "Add" or AddRange;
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
                case "Add" or AddRange or SetItem or SetItems:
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
        var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == "elementSelector");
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

    private List<ProjectionInput>? ReadDictionaryViewInputs(IPropertyReferenceOperation property)
    {
        if (property.Property.Name is not ("Keys" or "Values") || property.Instance is not { } receiver)
        {
            return null;
        }

        if (ReadDictionaryView(property) is { } values)
        {
            return [.. values.Select(CreateExactProjectionInput)];
        }

        if (ReadDictionaryProjection(receiver) is not { } projection)
        {
            return null;
        }

        var invocation = projection.Invocation;
        var keys = property.Property.Name == "Keys";
        List<ProjectionInput> additions = [.. ReadRetainedDictionaryEntries(projection.AddedEntries, projection.MatchesKeys)
            .Select(entry => keys ? entry.Key : entry.Value).Select(CreateExactProjectionInput)];
        var source = GetArgument(invocation, 0);
        if (IsKnownEmpty(ResolveProjectionValue(source)))
        {
            return additions;
        }

        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        var inputs = ReadDictionaryProjectionInputs(invocation, source, keySelector) ?? [CreateProjectionInput(source)];
        if (projection.ExcludedKeys.Count > 0)
        {
            inputs = [.. inputs.Where(CreateDictionaryKeyFilter(invocation, keySelector, selectedKey: null, projection.ExcludedKeys))];
        }

        if (keys)
        {
            return ReadDictionaryViewOutputs(property, inputs, additions, keySelector);
        }

        var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == "elementSelector");
        if (argument is null)
        {
            inputs.AddRange(additions);
            return inputs;
        }

        return ReadDictionaryViewOutputs(property, inputs, additions, ReadProjectionSelector(argument.Value));
    }

    private List<ProjectionInput>? ReadDictionaryViewOutputs(IPropertyReferenceOperation property, List<ProjectionInput> inputs,
        List<ProjectionInput> additions, ProjectionSelector? selector)
    {
        var outputs = selector is null ? null : ReadSelectorInputs(inputs, selector, requireExact: false);
        if (outputs is null)
        {
            return additions.Count == 0 ? null : [.. additions, CreateProjectionInput(property)];
        }

        outputs.AddRange(additions);
        return outputs;
    }

    private bool ExposesDictionaryProjection(IInvocationOperation invocation, bool? keys = null, ITypeSymbol? filterType = null,
        IOperation? selectedKey = null, HashSet<BoundConstant>? excludedKeys = null)
    {
        var source = GetArgument(invocation, 0);
        var members = ((INamedTypeSymbol)invocation.Type!).TypeArguments;
        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        var inputs = ReadDictionaryProjectionInputs(invocation, source, keySelector);
        var canSelect = CreateDictionaryKeyFilter(invocation, keySelector, selectedKey, excludedKeys ?? NoExcludedDictionaryKeys);
        return (keys is not false && ExposesMember(keySelector, members[0]))
            || (keys is not true && ExposesValue());

        bool ExposesValue()
        {
            var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == "elementSelector");
            if (argument is not null)
            {
                return ExposesMember(ReadProjectionSelector(argument.Value), members[1]);
            }

            return ExposesForProjectionInputs(source, inputs, input => canSelect(input) && input.ExposesCollection(filterType));
        }

        bool ExposesMember(ProjectionSelector? selector, ITypeSymbol resultType)
        {
            return ExposesForProjectionInputs(source, inputs, input => canSelect(input) && (selector is null
                ? ExposesOpaqueProjection(invocation, resultType, filterType)
                : BindProjection(selector, input).ExposesProjectionValues(selector, filterType)));
        }
    }

    private List<ProjectionInput>? ReadDictionaryProjectionInputs(IInvocationOperation invocation, IOperation source,
        ProjectionSelector? keySelector)
    {
        if (invocation.TargetMethod.Name != "ToFrozenDictionary" || keySelector is null || !UsesDefaultKeyEquality(invocation)
            || ReadProjectionSourceInputs(source, requireExact: true) is not { } inputs)
        {
            return ReadProjectionSourceInputs(source);
        }

        var seen = new HashSet<(ITypeSymbol Type, object Value)>();
        foreach (var input in inputs)
        {
            var projected = BindProjection(keySelector, input);
            var keys = projected.ReadProjectionValues(keySelector).Take(2).ToArray();
            if (keys.Length != 1 || ReadBoundConstant(keys[0], projected.ReadProjectionConstant) is not { Value: { } value } key)
            {
                return inputs;
            }

            if (!seen.Add((key.Type!, value)))
            {
                return [];
            }
        }

        return inputs;
    }

    private Func<ProjectionInput, bool> CreateDictionaryKeyFilter(IInvocationOperation invocation, ProjectionSelector? selector,
        IOperation? selectedKey, HashSet<BoundConstant> excludedKeys)
    {
        var requested = selectedKey is null ? null : ReadBoundConstant(selectedKey, ReadProjectionConstant);
        if (selector is null || !UsesDefaultKeyEquality(invocation)
            || (requested is null && excludedKeys.Count == 0))
        {
            return _ => true;
        }

        return input => MatchesProjectedKey(selector, input, requested, excludedKeys);
    }

    private bool UsesDefaultKeyEquality(IInvocationOperation invocation)
    {
        return invocation.TargetMethod.Name != "ToImmutableSortedDictionary"
            && invocation.Arguments.Where(argument => argument.Parameter!.Name is "keyComparer" or "comparer")
                .All(argument => UsesDefaultComparer(argument.Value));
    }

    private bool UsesDefaultComparer(IOperation comparer)
    {
        return ReadBoundConstant(comparer, ReadProjectionConstant) is { Value: null }
            || ResolveProjectionValue(comparer) is IPropertyReferenceOperation property && types.IsDefaultComparer(property.Property);
    }

    private bool MatchesProjectedKey(ProjectionSelector selector, ProjectionInput input, BoundConstant? requested,
        HashSet<BoundConstant> excludedKeys)
    {
        var projected = BindProjection(selector, input);
        return projected.ReadProjectionValues(selector).Any(value =>
            ReadBoundConstant(value, projected.ReadProjectionConstant) is not { } candidate
            || (!excludedKeys.Contains(candidate) && (requested is not { } key
                || (SymbolEqualityComparer.Default.Equals(candidate.Type, key.Type) && Equals(candidate.Value, key.Value)))));
    }
}
