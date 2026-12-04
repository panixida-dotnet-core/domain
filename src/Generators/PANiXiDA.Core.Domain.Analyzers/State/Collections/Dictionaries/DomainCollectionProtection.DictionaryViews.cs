using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private IEnumerable<IOperation>? ReadDictionaryView(IPropertyReferenceOperation property)
    {
        var name = property.Property.Name;
        if (name is not (nameof(IReadOnlyDictionary<,>.Keys) or nameof(IReadOnlyDictionary<,>.Values)) || !IsDictionaryType(property.Property.ContainingType))
        {
            return null;
        }

        var (receiver, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(property.Instance!));
        if (unknownContents)
        {
            return null;
        }

        var keys = name == nameof(IReadOnlyDictionary<,>.Keys);
        if (receiver is IPropertyReferenceOperation member)
        {
            var alternatives = ReadKnownPropertyValues(member)
                .Select(value => value is null ? null : ReadDictionaryMemberView(value, keys))
                .ToArray();
            if (alternatives.Length > 0 && alternatives.All(values => values is not null))
            {
                return alternatives.SelectMany(values => values!);
            }
        }

        return ReadDictionaryViewValues(receiver, keys);
    }

    private IEnumerable<IOperation>? ReadDictionaryMemberView(IOperation value, bool keys)
    {
        var (receiver, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(value));
        return unknownContents ? null : ReadDictionaryViewValues(receiver, keys);
    }

    private IEnumerable<IOperation>? ReadDictionaryViewValues(IOperation receiver, bool keys)
    {
        return ReadDictionaryEntries(receiver) is { } known
            ? ReadRetainedDictionaryEntries(known.Entries, known.DefaultComparer).Select(entry => keys ? entry.Key : entry.Value)
            : null;
    }

    private static IEnumerable<DictionaryEntry> ReadRetainedDictionaryEntries(
        List<DictionaryEntry> entries, bool defaultComparer)
    {
        var seen = new HashSet<(ITypeSymbol Type, object Value)>();
        for (var index = entries.Count - 1; index >= 0; index--)
        {
            var entry = entries[index];
            if (!defaultComparer || ReadConstantKey(entry.Key) is not { } candidate)
            {
                yield return entry;
            }
            else if (!seen.Contains(candidate))
            {
                yield return entry;
                if (entry.ReplacesEarlierValue)
                {
                    seen.Add(candidate);
                }
            }
        }
    }

    private bool? ExposesProjectedDictionaryView(IPropertyReferenceOperation property, ITypeSymbol? filterType = null)
    {
        var name = property.Property.Name;
        if (name is not (nameof(IReadOnlyDictionary<,>.Keys) or nameof(IReadOnlyDictionary<,>.Values)) || property.Instance is not { } receiver)
        {
            return null;
        }

        var (source, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(receiver));
        var keys = name == nameof(IReadOnlyDictionary<,>.Keys);
        if (IsDictionaryType(property.Property.ContainingType))
        {
            if (unknownContents)
            {
                return ExposesUnknownDictionaryView(property, filterType);
            }

            if (source is IPropertyReferenceOperation member
                && ExposesDictionaryMemberAlternatives(member, property, keys, filterType) is { } exposes)
            {
                return exposes;
            }
        }

        return ExposesProjectedDictionary(source, keys, filterType);
    }

    private bool? ExposesDictionaryMemberAlternatives(IPropertyReferenceOperation member, IPropertyReferenceOperation property,
        bool keys, ITypeSymbol? filterType)
    {
        var values = ReadKnownPropertyValues(member).ToArray();
        return values.Any(value => value is not null)
            ? values.Any(value => ExposesAlternative(value) ?? types.GetCollectionElements(property.Type)
                .Any(element => ExposesOpaqueProjection(property, element, filterType)))
            : null;

        bool? ExposesAlternative(IOperation? value)
        {
            if (value is null)
            {
                return null;
            }

            var (source, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(value));
            if (unknownContents)
            {
                return ExposesUnknownDictionaryView(property, filterType);
            }

            return ReadDictionaryViewValues(source, keys)?.Any(element => ExposesIndexedValue(element, filterType))
                ?? ExposesProjectedDictionary(source, keys, filterType);
        }
    }

    private bool ExposesUnknownDictionaryView(IPropertyReferenceOperation property, ITypeSymbol? filterType)
    {
        return (filterType is null || CanContainFilteredCollection(filterType)) && types.GetCollectionElements(property.Type)
            .Any(element => types.HasErasedType(element) || ExposesOpaqueProjection(property, element, filterType));
    }

    private List<ProjectionInput>? ReadDictionaryViewInputs(IPropertyReferenceOperation property)
    {
        if (property.Property.Name is not (nameof(IReadOnlyDictionary<,>.Keys) or nameof(IReadOnlyDictionary<,>.Values)) || property.Instance is not { } receiver)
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
        var keys = property.Property.Name == nameof(IReadOnlyDictionary<,>.Keys);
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

        var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == ElementSelectorParameterName);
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
}
