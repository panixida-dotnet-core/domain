using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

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

    private bool IsDictionaryType(INamedTypeSymbol type)
    {
        return type.Arity == 2 && (IsMutableDictionary(type) || types.IsReadOnlyWrapper(type)
            || types.IsProtectedCollectionType(type) || types.IsReadOnlyCollectionInterface(type));
    }

    private bool IsMutableDictionary(INamedTypeSymbol type)
    {
        return type.Name is "Dictionary" or "SortedDictionary" or "SortedList" or "ConcurrentDictionary"
            && types.RetainsConstructorElements(type);
    }

    internal bool? ExposesDictionaryOutput(IInvocationOperation invocation, IArgumentOperation argument, IParameterSymbol parameter)
    {
        if (invocation.TargetMethod.Name != nameof(Dictionary<,>.TryGetValue) || !IsDictionaryType(invocation.TargetMethod.ContainingType))
        {
            return null;
        }

        var value = argument.Value;
        var key = GetArgument(invocation, 0);
        return ExposesIndexedReceiverElement(invocation.Instance!, value, filterType: null,
            (analysis, source) => analysis.ExposesDictionarySourceValue(source, value, key),
            unknownContentsMayExpose: types.HasErasedType(parameter.Type) || HasUnprotectedType(parameter.Type));
    }

    private bool ExposesDictionaryValue(
        List<DictionaryEntry> entries, bool defaultComparer, IOperation key)
    {
        if (!defaultComparer || ReadConstantKey(ResolveProjectionValue(key)) is not { } requested)
        {
            return entries.Any(entry => ExposesUnprotectedCollection(entry.Value));
        }

        for (var position = entries.Count - 1; position >= 0; position--)
        {
            var entry = entries[position];
            if (ReadConstantKey(ResolveProjectionValue(entry.Key)) is not { } candidate)
            {
                if (ExposesUnprotectedCollection(entry.Value))
                {
                    return true;
                }

                continue;
            }

            if (!SymbolEqualityComparer.Default.Equals(candidate.Type, requested.Type) || !Equals(candidate.Value, requested.Value))
            {
                continue;
            }

            var exposes = ExposesUnprotectedCollection(entry.Value);
            if (exposes || entry.ReplacesEarlierValue)
            {
                return exposes;
            }
        }

        return false;
    }

    private static (ITypeSymbol Type, object Value)? ReadConstantKey(IOperation key)
    {
        while (key is IConversionOperation { OperatorMethod: null, Type.SpecialType: SpecialType.System_Object } conversion)
        {
            key = conversion.Operand;
        }

        return key.Type is { } type && key.ConstantValue is { HasValue: true, Value: { } value }
            ? (type, value)
            : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryEntries(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadDictionaryEntries(conversion.Operand);
        }

        if (source.Type is not INamedTypeSymbol type || !IsDictionaryType(type))
        {
            return null;
        }

        if (source is IObjectCreationOperation creation)
        {
            return types.IsReadOnlyWrapper(type)
                ? ReadDictionaryEntries(creation.Arguments[0].Value)
                : ReadDictionaryInitializer(creation, type);
        }

        if (source is IInvocationOperation invocation)
        {
            return ReadDictionaryInvocationEntries(invocation, type);
        }

        return types.IsImmutableCollectionType(type) && IsFrameworkEmpty(source, type)
            ? ([], type.Name == "ImmutableDictionary") : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryInvocationEntries(
        IInvocationOperation invocation, INamedTypeSymbol type)
    {
        if (types.IsImmutableCollectionCopy(invocation.TargetMethod)
            && ReadDictionaryCopySource(GetArgument(invocation, 0), out var keysKnown) is { } entries)
        {
            return (entries, keysKnown && UsesDefaultKeyEquality(invocation));
        }

        if (!types.IsImmutableCollectionType(type))
        {
            return null;
        }

        if (ReadBuilderSource(invocation) is { } original)
        {
            return ReadDictionaryEntries(original);
        }

        return invocation.Instance is { } instance && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, type)
            ? ReadDictionaryUpdate(invocation, instance) : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryInitializer(
        IObjectCreationOperation creation, INamedTypeSymbol type)
    {
        var source = creation.Arguments.FirstOrDefault(argument => types.IsCollection(argument.Parameter!.Type));
        var keysKnown = true;
        var entries = source is null ? [] : ReadDictionaryCopySource(source.Value, out keysKnown);
        if (entries is null)
        {
            return null;
        }

        if (creation.Initializer is { } initializer)
        {
            foreach (var item in initializer.Initializers)
            {
                switch (item)
                {
                    case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Arguments.Length: 1 } target } assignment:
                        entries.Add(new DictionaryEntry(target.Arguments[0].Value, assignment.Value));
                        break;
                    case IInvocationOperation addition
                        when SymbolEqualityComparer.Default.Equals(addition.TargetMethod.ContainingType, type):
                        entries.Add(new DictionaryEntry(GetArgument(addition, 0), GetArgument(addition, 1)));
                        break;
                    default:
                        return null;
                }
            }
        }

        var defaultComparer = keysKnown && type.Name == "Dictionary"
            && creation.Arguments.All(argument => argument == source || argument.Parameter!.Type.SpecialType == SpecialType.System_Int32);
        return (entries, defaultComparer);
    }

    private List<DictionaryEntry>? ReadDictionaryCopySource(IOperation source, out bool keysKnown)
    {
        keysKnown = true;
        if (ReadDictionaryEntries(source) is { } dictionary)
        {
            if (dictionary.Entries.Count <= 1)
            {
                keysKnown = dictionary.Entries.All(entry => !entry.KeyMayBeAbsent);
                return dictionary.Entries;
            }

            if (dictionary.DefaultComparer)
            {
                var candidates = ReadRetainedDictionaryEntries(dictionary.Entries, defaultComparer: true).Reverse().ToList();
                keysKnown = candidates.All(entry => entry.ReplacesEarlierValue && !entry.KeyMayBeAbsent);
                return candidates;
            }

            var retained = ReadCaseInsensitiveDictionaryEntries(source, dictionary.Entries);
            keysKnown = retained is not null;
            return retained ?? dictionary.Entries;
        }

        return ReadDictionaryPairEntries(source, out keysKnown);
    }

    private List<DictionaryEntry>? ReadDictionaryPairEntries(IOperation source, out bool keysKnown)
    {
        keysKnown = true;
        if (ReadIndexedSequenceSnapshot(source) is not { } snapshot)
        {
            return null;
        }

        keysKnown = snapshot.TracksContents;
        var entries = new List<DictionaryEntry>();
        for (var index = 0; index < snapshot.Elements.Count; index++)
        {
            var alternatives = ReadIndexedElementAlternatives(index, snapshot.Elements[index], snapshot.Stages).ToArray();
            keysKnown &= alternatives.Length == 1;
            foreach (var entry in alternatives.SelectMany(alternative => alternative.Analysis.ReadDictionaryPairAlternatives(alternative.Value)))
            {
                if (entry is { } known)
                {
                    entries.Add(known);
                }
                else
                {
                    keysKnown = false;
                    if (HasCollectionBearingPairValue(source))
                    {
                        return null;
                    }
                }
            }
        }

        return keysKnown || entries.Count != 0 ? entries : null;
    }

    private bool HasCollectionBearingPairValue(IOperation source) =>
        types.GetCollectionElements(source.Type).OfType<INamedTypeSymbol>().Where(types.IsKeyValuePair)
            .Any(pair => HasUnprotectedType(pair.TypeArguments[1]));

    private IEnumerable<DictionaryEntry?> ReadDictionaryPairAlternatives(IOperation value)
    {
        var candidates = ReadDictionaryPairValues(value, []).Distinct().ToArray();
        var isSingle = candidates.Length == 1;
        foreach (var candidate in candidates)
        {
            var arguments = ReadKeyValuePairArguments(candidate);
            yield return arguments.Length == 2
                ? new DictionaryEntry(ResolveProjectionValue(FindArgumentValue(arguments, 0)!),
                    ResolveProjectionValue(FindArgumentValue(arguments, 1)!), replacesEarlierValue: isSingle, keyMayBeAbsent: !isSingle)
                : null;
        }
    }

    private IEnumerable<IOperation> ReadDictionaryPairValues(IOperation value, HashSet<IOperation> visitedChoices)
    {
        value = ResolveMemberReceiver(value);
        if (value is not (IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation))
        {
            return [value];
        }

        return visitedChoices.Add(value)
            ? ReadValueAlternatives(value, ReadProjectionConstant).SelectMany(candidate => ReadDictionaryPairValues(candidate, visitedChoices))
            : [];
    }

    private ImmutableArray<IArgumentOperation> ReadKeyValuePairArguments(IOperation receiver)
    {
        return ResolveMemberReceiver(receiver) switch
        {
            IObjectCreationOperation creation when types.IsKeyValuePair(creation.Type!) =>
                creation.Arguments,
            IInvocationOperation invocation when types.IsKeyValuePairFactory(invocation.TargetMethod) =>
                invocation.Arguments,
            IConversionOperation { OperatorMethod: null } conversion => ReadKeyValuePairArguments(conversion.Operand),
            IPropertyReferenceOperation { Property.Name: "Value", Property.ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable =>
                ReadKeyValuePairArguments(nullable.Instance!),
            IPropertyReferenceOperation property when types.IsKeyValuePair(property.Property.ContainingType)
                && FindArgumentValue(ReadKeyValuePairArguments(property.Instance!), ReadTupleOrPairMemberOrdinal(property.Property)) is { } member =>
                ReadKeyValuePairArguments(member),
            _ => []
        };
    }

    private List<DictionaryEntry>? ReadCaseInsensitiveDictionaryEntries(
        IOperation source, List<DictionaryEntry> entries)
    {
        if (ResolveProjectionValue(source) is not IObjectCreationOperation creation || creation.Arguments.Length != 1
            || ResolveProjectionValue(creation.Arguments[0].Value) is not IPropertyReferenceOperation property
            || !types.IsOrdinalIgnoreCaseComparer(property.Property))
        {
            return null;
        }

        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var retained = new List<DictionaryEntry>();
        foreach (var entry in entries)
        {
            if (ReadConstantKey(entry.Key) is not { Value: string text })
            {
                return null;
            }

            if (positions.TryGetValue(text, out var index))
            {
                retained[index] = new DictionaryEntry(retained[index].Key, entry.Value);
            }
            else
            {
                positions.Add(text, retained.Count);
                retained.Add(entry);
            }
        }

        return retained;
    }

    private IEnumerable<IOperation>? ReadDictionaryView(IPropertyReferenceOperation property)
    {
        var name = property.Property.Name;
        if (name is not ("Keys" or "Values") || !IsDictionaryType(property.Property.ContainingType))
        {
            return null;
        }

        var (receiver, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(property.Instance!));
        return !unknownContents && ReadDictionaryEntries(receiver) is { } known
            ? ReadRetainedDictionaryEntries(known.Entries, known.DefaultComparer).Select(entry => name == "Keys" ? entry.Key : entry.Value)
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

    private bool? ExposesKnownDictionaryEntries(IInvocationOperation invocation)
    {
        if (ReadDictionaryEntries(invocation) is not { DefaultComparer: true } known)
        {
            return null;
        }

        foreach (var entry in ReadRetainedDictionaryEntries(known.Entries, defaultComparer: true))
        {
            if (ReadConstantKey(entry.Key) is null)
            {
                return null;
            }

            if (ExposesUnprotectedCollection(entry.Value))
            {
                return true;
            }
        }

        return false;
    }
}
