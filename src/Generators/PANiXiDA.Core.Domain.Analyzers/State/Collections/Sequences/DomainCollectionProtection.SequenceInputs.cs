using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private List<ProjectionInput>? ReadProjectionSourceInputs(IOperation source, bool requireExact = false)
    {
        var usesBoundCollection = projectedInputs.Count != 0 && source.DescendantsAndSelf().Any(operation =>
            operation is IParameterReferenceOperation or ILocalReferenceOperation
            && ResolveIndexedReceiver(operation) is IParameterReferenceOperation reference && IsBoundCollection(reference));
        return !usesBoundCollection && ReadListElements(source) is { } elements
            ? [.. elements.Select(CreateExactProjectionInput)] : ReadSequenceInputs(source, requireExact);
    }

    private List<ProjectionInput>? ReadSequenceInputs(IOperation source, bool requireExact)
    {
        if (ReadProjectedIndexedSnapshot(source) is { Stages.Length: > 0 } snapshot)
        {
            return ReadIndexedProjectionInputs(snapshot.Elements, snapshot.Stages, snapshot.TracksContents, requireExact);
        }

        source = ResolveProjectionValue(source);
        if (!requireExact && ReadRepeatedSequence(source) is { } repeated)
        {
            return repeated.Count == 0 ? [] : [CreateExactProjectionInput(repeated.Element)];
        }

        return source switch
        {
            IInvocationOperation invocation when !requireExact && types.IsEnumerableRepeat(invocation.TargetMethod) =>
                [CreateExactProjectionInput(GetArgument(invocation, 0))],
            IInvocationOperation invocation when types.IsSequenceProjection(invocation.TargetMethod) =>
                ReadProjectionInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableWhere(invocation.TargetMethod) =>
                ReadWhereInputs(GetArgument(invocation, 0), GetArgument(invocation, 1), requireExact),
            IInvocationOperation invocation when IsListSelection(invocation.TargetMethod) =>
                ReadListSelectionInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableSelection(invocation.TargetMethod) => ReadSelectionInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableElementAddition(invocation.TargetMethod) =>
                ReadAddedInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableElementPreserving(invocation.TargetMethod) =>
                ReadPreservedInputs(invocation, requireExact),
            IInvocationOperation invocation when IsCollectionCopy(invocation.TargetMethod) =>
                ReadSequenceInputs(GetCollectionCopySource(invocation), requireExact),
            IPropertyReferenceOperation property when !requireExact && ReadDictionaryViewInputs(property) is { } inputs => inputs,
            _ => ReadElementInputs(source)
        };
    }

    private List<ProjectionInput>? ReadIndexedProjectionInputs(List<IOperation> elements, ImmutableArray<IndexedMutation>[] stages,
        bool tracksContents, bool requireExact)
    {
        if (requireExact && !tracksContents)
        {
            return null;
        }

        var inputs = new List<ProjectionInput>();
        for (var index = 0; index < elements.Count; index++)
        {
            var alternatives = ReadIndexedElementAlternatives(index, elements[index], stages).ToArray();
            if (requireExact && alternatives.Length != 1)
            {
                return null;
            }

            inputs.AddRange(alternatives.Select(candidate => candidate.Analysis.CreateExactProjectionInput(candidate.Value)));
        }

        return inputs;
    }

    private List<ProjectionInput>? ReadElementInputs(IOperation source)
    {
        var elements = source.Type is { } type && types.IsMemoryView(type) ? ReadMemoryElements(source) : ReadListElements(source);
        return elements is null ? null : [.. elements.Select(CreateExactProjectionInput)];
    }

    private List<ProjectionInput>? ReadPositionalInputs(IOperation source)
    {
        return ReadSequenceInputs(source, requireExact: true);
    }

    private List<ProjectionInput>? ReadFlattenedSequenceInputs(IOperation sequence, bool requireExact)
    {
        if (ReadProjectedIndexedSnapshot(sequence, afterReturn: true) is { Stages.Length: > 0 } snapshot)
        {
            return ReadIndexedProjectionInputs(snapshot.Elements, snapshot.Stages, snapshot.TracksContents, requireExact);
        }

        return ReadSequenceInputs(sequence, requireExact);
    }

    private IOperation[]? ReadSelectorOutputs(ProjectionSelector selector, bool requireExact)
    {
        return ReadSelectorOutputs(ReadProjectionValues(selector), selector.Operation, requireExact);
    }

    private IOperation[]? ReadSelectorOutputs(IEnumerable<IOperation> values, IAnonymousFunctionOperation selector, bool requireExact,
        bool flatten = false)
    {
        var outputs = values.Select(value => flatten && ReadProjectedIndexedSnapshot(value, afterReturn: true) is { Stages.Length: > 0 }
            ? value : ResolveProjectionOutput(value, selector)).Distinct().ToArray();
        return outputs.Length == 0 || (requireExact && outputs.Length != 1) ? null : outputs;
    }

    private List<ProjectionInput>? ReadWhereInputs(IOperation source, IOperation predicate, bool requireExact)
    {
        var selector = ReadProjectionSelector(predicate);
        if (ReadSequenceInputs(source, requireExact) is not { } inputs)
        {
            return Match(CreateProjectionInput(source)) == false ? [] : null;
        }

        var retained = FilterInputs(inputs, requireExact, Match);
        return selector is not null && retained is not null
            ? [.. retained.Select(input => CarrySelectorMutations(selector, input, filterFalseResults: true))] : retained;

        bool? Match(ProjectionInput input) => selector is null ? null
            : BindProjection(selector, input).ReadPredicate(selector);
    }

    private bool? ReadPredicate(ProjectionSelector selector)
    {
        var possibilities = ReadProjectionValues(selector)
            .Select(value => ReadBoundConstant(value, ReadProjectionConstant)?.Value as bool?).Distinct().Take(2).ToArray();
        return possibilities.Length == 1 ? possibilities[0] : null;
    }

    private List<ProjectionInput>? ReadSelectionInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == nameof(Enumerable.OfType))
        {
            var resultType = UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]);
            return ReadSequenceInputs(source, requireExact) is { } inputs ? FilterInputs(inputs, requireExact,
                input => ReadTypeFilterMatch(new DomainCollectionProtection(types, input.Bindings, activeIndexedAssignments)
                    .ResolveProjectionValue(input.Value!), resultType)) : null;
        }

        if (IsEmptyPartition(invocation))
        {
            return [];
        }

        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is not null && ReadPartitionRange(invocation, exact.Count) is { } range)
        {
            var (start, count) = range;
            return exact.GetRange(start, count);
        }

        return requireExact ? null : exact ?? ReadSequenceInputs(source, requireExact: false);
    }

    private List<ProjectionInput>? ReadPreservedInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var name = invocation.TargetMethod.Name;
        if (name is nameof(Enumerable.AsEnumerable) or nameof(Enumerable.Cast) or Reverse)
        {
            var inputs = ReadSequenceInputs(source, requireExact);
            if (name == Reverse)
            {
                inputs?.Reverse();
            }

            return inputs;
        }

        var retained = ReadDistinctInputs(invocation, source, requireExact);
        return retained is not null && name == CollectionMethodNames.DistinctBy
            && ReadProjectionSelector(GetArgument(invocation, 1)) is { } selector
            ? [.. retained.Select(input => CarrySelectorMutations(selector, input, filterFalseResults: false))]
            : retained;
    }

    private List<ProjectionInput>? ReadDistinctInputs(IInvocationOperation invocation, IOperation source, bool requireExact)
    {
        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is { Count: <= 1 })
        {
            return exact;
        }

        if (exact is not null && HasConstantDistinctKey(invocation))
        {
            return [exact[0]];
        }

        return requireExact ? null : exact ?? ReadSequenceInputs(source, requireExact: false);
    }

    private static List<T>? FilterInputs<T>(List<T> inputs, bool requireExact, Func<T, bool?> matches)
    {
        var retained = new List<T>();
        foreach (var input in inputs)
        {
            var match = matches(input);
            if (match is null && requireExact)
            {
                return null;
            }

            if (match != false)
            {
                retained.Add(input);
            }
        }

        return retained;
    }
}
