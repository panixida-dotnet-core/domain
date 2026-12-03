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
        return !unknownContents && ReadDictionaryEntries(receiver) is { } known
            ? ReadRetainedDictionaryEntries(known.Entries, known.DefaultComparer).Select(entry => name == nameof(IReadOnlyDictionary<,>.Keys) ? entry.Key : entry.Value)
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
        return unknownContents && IsDictionaryType(property.Property.ContainingType)
            ? ExposesUnknownDictionaryView(property, filterType)
            : ExposesProjectedDictionary(source, keys: name == nameof(IReadOnlyDictionary<,>.Keys), filterType);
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
