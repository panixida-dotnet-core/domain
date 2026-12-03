using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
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
            IPropertyReferenceOperation { Property.Name: nameof(Nullable<>.Value), Property.ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable =>
                ReadKeyValuePairArguments(nullable.Instance!),
            IPropertyReferenceOperation property when types.IsKeyValuePair(property.Property.ContainingType)
                && FindArgumentValue(ReadKeyValuePairArguments(property.Instance!), ReadTupleOrPairMemberOrdinal(property.Property)) is { } member =>
                ReadKeyValuePairArguments(member),
            _ => []
        };
    }
}
