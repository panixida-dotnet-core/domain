using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const int MaxProjectionInputs = 64;

    private bool ExposesProjectedElements(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        var (source, projection) = ReadProjectionArguments(invocation);
        var sourceInputs = ReadProjectionSourceInputs(source);
        if (sourceInputs is { Count: 0 })
        {
            return false;
        }

        var selector = ReadProjectionSelector(projection);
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

    private static (IOperation Source, IOperation Projection) ReadProjectionArguments(IInvocationOperation invocation) =>
        invocation.TargetMethod.Name == nameof(List<>.ConvertAll) && invocation.Instance is { } receiver
            ? (receiver, GetArgument(invocation, 0))
            : (GetArgument(invocation, 0), GetArgument(invocation, 1));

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

    private List<IOperation>? ReadProjectionElements(IInvocationOperation invocation) =>
        ReadUnboundElements(ReadProjectionInputs(invocation, requireExact: true));

    private List<IOperation>? ReadUnboundElements(List<ProjectionInput>? inputs) =>
        inputs is null || inputs.Any(RequiresAdditionalBinding) ? null : [.. inputs.Select(input => input.Value!)];

    private List<ProjectionInput>? ReadProjectionInputs(IInvocationOperation invocation, bool requireExact)
    {
        var (source, projection) = ReadProjectionArguments(invocation);
        var inputs = ReadSequenceInputs(source, requireExact);
        if (inputs is null or { Count: 0 })
        {
            return inputs;
        }

        if (ReadProjectionSelector(projection) is not { } selector)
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
}
