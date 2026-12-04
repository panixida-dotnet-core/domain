using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const string KeyComparerParameterName = "keyComparer";
    private const string ComparerParameterName = "comparer";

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
                case nameof(ImmutableDictionary<,>.WithComparers):
                    matchesKeys &= update.TargetMethod.ContainingType.Name == nameof(ImmutableDictionary<,>) && UsesDefaultKeyEquality(update);
                    break;
                case Remove or RemoveRange or nameof(ImmutableDictionary<,>.Add) or AddRange or SetItem or SetItems:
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
            var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == ElementSelectorParameterName);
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
        if (invocation.TargetMethod.Name != CollectionMethodNames.ToFrozenDictionary || keySelector is null || !UsesDefaultKeyEquality(invocation)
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
        return invocation.TargetMethod.Name != nameof(ImmutableSortedDictionary.ToImmutableSortedDictionary)
            && invocation.Arguments.Where(argument => argument.Parameter!.Name is KeyComparerParameterName or ComparerParameterName)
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
