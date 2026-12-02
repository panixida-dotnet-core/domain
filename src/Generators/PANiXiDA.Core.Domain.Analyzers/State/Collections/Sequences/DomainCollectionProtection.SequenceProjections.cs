using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const int MaxProjectionInputs = 64;

    private List<IOperation>? ReadAddedElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements)
        {
            return null;
        }

        var name = invocation.TargetMethod.Name;
        if (name == nameof(Enumerable.DefaultIfEmpty))
        {
            if (elements.Count != 0)
            {
                return elements;
            }

            return invocation.Arguments.Length == 2 ? [GetArgument(invocation, 1)] : null;
        }

        return AddElements(elements, name, GetArgument(invocation, 1), element => element, ReadListElements);
    }

    private bool ExposesAddedElements(
        IInvocationOperation invocation, Func<IOperation, bool> exposesSource, Func<IOperation, bool> exposesElement)
    {
        var source = GetArgument(invocation, 0);
        var methodName = invocation.TargetMethod.Name;
        if (methodName == nameof(Enumerable.DefaultIfEmpty))
        {
            return exposesSource(source) || (invocation.Arguments.Length == 2
                && !HasKnownElements(source) && exposesElement(GetArgument(invocation, 1)));
        }

        return exposesSource(source) || (methodName == nameof(Enumerable.Concat)
            ? exposesSource(GetArgument(invocation, 1))
            : exposesElement(GetArgument(invocation, 1)));
    }

    private bool HasKnownElements(IOperation source)
    {
        if (ReadListElements(source) is { } elements)
        {
            return elements.Count != 0;
        }

        if (ReadRepeatedSequence(source) is not null)
        {
            return true;
        }

        return ResolveConditionalAccess(source) is IInvocationOperation invocation
            && types.IsEnumerableElementAddition(invocation.TargetMethod)
            && invocation.TargetMethod.Name != nameof(Enumerable.Concat);
    }

    private static bool ExposesRepeatedElements(IInvocationOperation invocation, Func<IOperation, bool> exposesElement)
    {
        return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) is not <= 0
            && exposesElement(GetArgument(invocation, 0));
    }

    private bool ExposesProjectedElements(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        var source = GetArgument(invocation, 0);
        var sourceInputs = ReadProjectionSourceInputs(source);
        if (sourceInputs is { Count: 0 })
        {
            return false;
        }

        var selector = ReadProjectionSelector(GetArgument(invocation, 1));
        if (invocation.TargetMethod.Name == nameof(Enumerable.SelectMany))
        {
            return ExposesFlattenedProjection(invocation, selector, source, sourceInputs, filterType);
        }

        if (selector is null)
        {
            return ExposesOpaqueProjection(invocation, filterType);
        }

        return ExposesForProjectionInputs(source, sourceInputs, input =>
            BindProjection(selector, input).ExposesProjectionValues(selector, filterType));
    }

    private bool ExposesFlattenedProjection(IInvocationOperation invocation, ProjectionSelector? collectionSelector,
        IOperation source, List<ProjectionInput>? sourceInputs, ITypeSymbol? filterType)
    {
        var returnsFlattened = invocation.TargetMethod.Parameters.Length == 2;
        var resultSelector = returnsFlattened ? null : ReadProjectionSelector(GetArgument(invocation, 2));
        if (collectionSelector is null && resultSelector is null)
        {
            return ExposesOpaqueProjection(invocation, filterType);
        }

        return ExposesForProjectionInputs(source, sourceInputs, ExposesValues);

        bool ExposesValues(ProjectionInput outer)
        {
            var projected = collectionSelector is null ? this : BindProjection(collectionSelector, outer);
            var sequences = collectionSelector is null ? [] : projected.ReadProjectionValues(collectionSelector).ToArray();
            if (returnsFlattened)
            {
                return sequences.Any(value => projected.ExposesReturnedSequence(value, filterType));
            }

            return projected.ExposesFlattenedResult(invocation, collectionSelector, resultSelector, sequences, outer, filterType);
        }
    }

    private bool ExposesFlattenedResult(IInvocationOperation invocation, ProjectionSelector? collectionSelector,
        ProjectionSelector? resultSelector, IOperation[] sequences, ProjectionInput outer,
        ITypeSymbol? filterType)
    {
        if (resultSelector is null)
        {
            return ExposesOpaqueProjection(invocation, filterType)
                && sequences.Any(sequence => !IsKnownEmpty(sequence) && ReadListElements(sequence) is not { Count: 0 });
        }

        return collectionSelector is null
            ? BindProjection(resultSelector, outer).ExposesProjectionValues(resultSelector, filterType)
            : sequences.Any(sequence => ExposesForProjectionInputs(sequence, ReadFlattenedSequenceInputs(sequence, requireExact: false), item =>
                BindProjection(resultSelector, outer, item).ExposesProjectionValues(resultSelector, filterType)));
    }

    private bool ExposesForProjectionInputs(IOperation source, List<ProjectionInput>? inputs, Func<ProjectionInput, bool> exposes)
    {
        if (IsKnownEmpty(ResolveProjectionValue(source)))
        {
            return false;
        }

        return inputs?.Any(exposes) ?? exposes(CreateProjectionInput(source));
    }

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
            IInvocationOperation invocation when types.IsEnumerableProjection(invocation.TargetMethod) =>
                ReadProjectionInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableWhere(invocation.TargetMethod) => ReadWhereInputs(invocation, requireExact),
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

    private List<IOperation>? ReadProjectionElements(IInvocationOperation invocation)
    {
        var inputs = ReadProjectionInputs(invocation, requireExact: true);
        return inputs is null || inputs.Any(RequiresAdditionalBinding) ? null : [.. inputs.Select(input => input.Value!)];
    }

    private List<ProjectionInput>? ReadProjectionInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var inputs = ReadSequenceInputs(source, requireExact);
        if (inputs is null or { Count: 0 })
        {
            return inputs;
        }

        if (ReadProjectionSelector(GetArgument(invocation, 1)) is not { } selector)
        {
            return null;
        }

        return invocation.TargetMethod.Name == nameof(Enumerable.SelectMany)
            ? ReadFlattenedInputs(invocation, inputs, selector, requireExact) : ReadSelectorInputs(inputs, selector, requireExact);
    }

    private List<ProjectionInput>? ReadSelectorInputs(List<ProjectionInput> inputs, ProjectionSelector selector, bool requireExact)
    {
        var results = new List<ProjectionInput>();
        foreach (var input in inputs)
        {
            if (ReadSelectorInputOutputs(selector, input, requireExact) is not { } alternatives
                || alternatives.Count > MaxProjectionInputs - results.Count)
            {
                return null;
            }

            results.AddRange(alternatives);
        }

        return results;
    }

    private List<ProjectionInput>? ReadSelectorInputOutputs(ProjectionSelector selector, ProjectionInput input, bool requireExact)
    {
        var projected = BindProjection(selector, input);
        var outcomes = projected.ReadProjectionValues(selector).ToArray();
        var receiver = selector.Operation.Symbol.Parameters[0];
        var returned = outcomes.Where(value => ResolveIndexedReceiver(value) is IParameterReferenceOperation parameter
            && SymbolEqualityComparer.Default.Equals(parameter.Parameter, receiver)).ToArray();
        var updated = projected.CarryIndexedMutations(selector, receiver, input, returned);
        if (ReferenceEquals(input, updated))
        {
            return projected.ReadSelectorOutputs(outcomes, selector.Operation, requireExact)?.Select(projected.CreateExactProjectionInput).ToList();
        }

        if (returned.Length == outcomes.Length)
        {
            return [updated];
        }

        return requireExact ? null : [updated, .. outcomes.Except(returned).Select(value => projected.ResolveProjectionOutput(value, selector.Operation))
            .Distinct().Select(projected.CreateExactProjectionInput)];
    }

    private List<ProjectionInput>? ReadFlattenedInputs(IInvocationOperation invocation, List<ProjectionInput> inputs,
        ProjectionSelector collectionSelector, bool requireExact)
    {
        var hasResultSelector = invocation.TargetMethod.Parameters.Length == 3;
        var resultSelector = hasResultSelector ? ReadProjectionSelector(GetArgument(invocation, 2)) : null;
        if (hasResultSelector && resultSelector is null)
        {
            return null;
        }

        var results = new List<ProjectionInput>();
        foreach (var outer in inputs)
        {
            var projected = BindProjection(collectionSelector, outer);
            if (projected.ReadSelectorOutputs(projected.ReadProjectionValues(collectionSelector), collectionSelector.Operation, requireExact,
                    flatten: true) is not { } sequences)
            {
                return null;
            }

            if (!projected.AddFlattenedInputs(results, sequences, resultSelector, outer, requireExact))
            {
                return null;
            }
        }

        return results;
    }

    private bool AddFlattenedInputs(List<ProjectionInput> results, IOperation[] sequences, ProjectionSelector? resultSelector,
        ProjectionInput outer, bool requireExact)
    {
        foreach (var sequence in sequences)
        {
            if (ReadFlattenedSequenceInputs(sequence, requireExact) is not { } items)
            {
                return false;
            }

            if (resultSelector is null)
            {
                if (items.Count > MaxProjectionInputs - results.Count)
                {
                    return false;
                }

                results.AddRange(items);
                continue;
            }

            foreach (var item in items)
            {
                var projected = BindProjection(resultSelector, outer, item);
                if (projected.ReadSelectorOutputs(resultSelector, requireExact) is not { } outputs
                    || outputs.Length > MaxProjectionInputs - results.Count)
                {
                    return false;
                }

                results.AddRange(outputs.Select(projected.CreateExactProjectionInput));
            }
        }

        return true;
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

    private List<ProjectionInput>? ReadWhereInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var selector = ReadProjectionSelector(GetArgument(invocation, 1));
        if (ReadSequenceInputs(source, requireExact) is not { } inputs)
        {
            return Match(CreateProjectionInput(source)) == false ? [] : null;
        }

        var retained = FilterInputs(inputs, requireExact, Match);
        return selector is not null && retained is not null
            ? [.. retained.Select(input => CarryPredicateMutations(selector, input))] : retained;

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
        if (name is "AsEnumerable" or "Cast" or Reverse)
        {
            var inputs = ReadSequenceInputs(source, requireExact);
            if (name == Reverse)
            {
                inputs?.Reverse();
            }

            return inputs;
        }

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

    private List<ProjectionInput>? ReadAddedInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var name = invocation.TargetMethod.Name;
        if (name == nameof(Enumerable.DefaultIfEmpty))
        {
            return ReadDefaultInputs(invocation, source, requireExact);
        }

        if (ReadSequenceInputs(source, requireExact) is not { } inputs)
        {
            return null;
        }

        return AddElements(inputs, name, GetArgument(invocation, 1), CreateExactProjectionInput,
            sequence => ReadSequenceInputs(sequence, requireExact));
    }

    private static List<T>? AddElements<T>(List<T> inputs, string name, IOperation following, Func<IOperation, T> createElement,
        Func<IOperation, List<T>?> readSequence)
    {
        switch (name)
        {
            case nameof(Enumerable.Append):
                inputs.Add(createElement(following));
                break;
            case nameof(Enumerable.Prepend):
                inputs.Insert(0, createElement(following));
                break;
            default:
                if (readSequence(following) is not { } appended)
                {
                    return null;
                }

                inputs.AddRange(appended);
                break;
        }

        return inputs;
    }

    private List<ProjectionInput>? ReadDefaultInputs(IInvocationOperation invocation, IOperation source, bool requireExact)
    {
        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is { Count: > 0 })
        {
            return exact;
        }

        if (!requireExact && HasKnownElements(source))
        {
            return ReadSequenceInputs(source, requireExact: false);
        }

        if (invocation.Arguments.Length != 2)
        {
            return null;
        }

        var fallback = CreateExactProjectionInput(GetArgument(invocation, 1));
        if (exact is not null)
        {
            return [fallback];
        }

        var possible = requireExact ? null : ReadSequenceInputs(source, requireExact: false);
        possible?.Add(fallback);
        return possible;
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
