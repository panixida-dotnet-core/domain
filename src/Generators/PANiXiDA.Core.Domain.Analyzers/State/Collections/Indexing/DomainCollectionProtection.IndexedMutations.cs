using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class IndexedMutation(ImmutableArray<IOperation> indices, IOperation value, DomainCollectionProtection analysis,
        bool replacesPreviousValue, long? sequenceIndex)
    {
        public ImmutableArray<IOperation> Indices { get; } = indices;

        public bool ReplacesPreviousValue { get; } = replacesPreviousValue;

        public long? SequenceIndex { get; } = sequenceIndex;

        public IOperation Value { get; } = value;

        public DomainCollectionProtection Analysis { get; } = analysis;
    }

    private (List<IOperation> Elements, ImmutableArray<IndexedMutation>[] Stages, bool TracksContents)? ReadIndexedSequenceSnapshot(
        IOperation argument, bool afterReturn = false)
    {
        var receiver = ResolveIndexedReceiver(argument);
        if (ReadListElements(receiver) is not { } elements)
        {
            return null;
        }

        if (receiver is not IParameterReferenceOperation parameter)
        {
            return (elements, [], true);
        }

        var read = UnwrapPreservingConversions(argument);
        var operation = FindEnclosingSelector(read)!;
        var sequenceRead = afterReturn ? null : read;
        var tracksContents = !HasUntrackedIndexedReceiverUse(parameter.Parameter, operation, sequenceRead);
        var selector = ReadProjectionSelector(operation.Parent!)!;
        var input = projectedInputs[parameter.Parameter];
        var current = CarryIndexedMutations(selector, parameter.Parameter, input, [read], sequenceRead);
        var stages = current.IndexedMutations.Reverse().Concat(ReadIndexedReceiverInputs(input.Value!)
            .SelectMany(previous => previous.IndexedMutations.Reverse())).ToArray();
        return (elements, stages, tracksContents);
    }

    private BoundConstant? ReadGuaranteedIndexedConstant(int index, IOperation element, ImmutableArray<IndexedMutation>[] stages)
    {
        var alternatives = ReadIndexedElementAlternatives(index, element, stages)
            .Select(candidate => ReadBoundConstant(candidate.Value, candidate.Analysis.ReadProjectionConstant)).Distinct().Take(2).ToArray();
        return alternatives.Length == 1 ? alternatives[0] : null;
    }

    private IEnumerable<(IOperation Value, DomainCollectionProtection Analysis)> ReadIndexedElementAlternatives(int index, IOperation element,
        ImmutableArray<IndexedMutation>[] stages)
    {
        foreach (var stage in stages)
        {
            var writes = stage.Where(write => write.SequenceIndex is null || write.SequenceIndex == index).ToArray();
            foreach (var write in writes)
            {
                yield return (write.Value, write.Analysis);
            }

            if (writes.Any(write => write.SequenceIndex == index && write.ReplacesPreviousValue))
            {
                yield break;
            }
        }

        yield return (element, this);
    }

    private ProjectionInput CarryPredicateMutations(ProjectionSelector selector, ProjectionInput input)
    {
        var projected = BindProjection(selector, input);
        var retained = projected.ReadProjectionValues(selector)
            .Where(value => ReadBoundConstant(value, projected.ReadProjectionConstant) is not { Value: false });
        return projected.CarryIndexedMutations(selector, selector.Operation.Symbol.Parameters[0], input, retained);
    }

    private ProjectionInput CarryIndexedMutations(ProjectionSelector selector, IParameterSymbol receiver, ProjectionInput input,
        IEnumerable<IOperation> retainedValues, IOperation? sequenceRead = null)
    {
        if (selector.WrittenVariables.Contains(receiver, SymbolEqualityComparer.Default))
        {
            return input;
        }

        var assignments = selector.Operation.Body.Descendants().OfType<IAssignmentOperation>()
            .Where(assignment => assignment is ISimpleAssignmentOperation or ICoalesceAssignmentOperation
                && FindEnclosingSelector(assignment) == selector.Operation)
            .Select(assignment => (Assignment: assignment, Indices: ReadIndexedWriteIndices(receiver, assignment)))
            .Where(write => !write.Indices.IsEmpty).ToArray();
        if (assignments.Length == 0)
        {
            return input;
        }

        var retained = retainedValues.ToArray();
        if (retained.Length == 0)
        {
            return input;
        }

        var flow = ReadSelectorFlow(selector.Operation);
        var canReplacePrevious = flow is not null && !HasUntrackedIndexedReceiverUse(receiver, selector.Operation, sequenceRead);
        var mutations = ImmutableArray.CreateBuilder<IndexedMutation>();
        foreach (var (assignment, indices) in assignments)
        {
            var overwrites = new Lazy<ILookup<BasicBlock, int>>(() => assignments
                .Where(write => IsDefiniteIndexedStore(write.Assignment, receiver) && MatchIndices(indices, write.Indices) == true)
                .SelectMany(write => FindFlowPositions(flow!, write.Assignment))
                .ToLookup(position => position.Block, position => position.Index));
            if (retained.Any(outcome => CanReachRetainedValue(flow, assignment, outcome, overwrites, sequenceRead))
                && (assignment is not ICoalesceAssignmentOperation || !HasNonNullIndexedCell(receiver, indices, selector.Operation,
                    assignments.Where(write => MatchIndices(indices, write.Indices) != false).Select(write => write.Assignment),
                    sequenceRead)))
            {
                var analysis = new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments.Add(assignment));
                var replacesPrevious = canReplacePrevious && retained.All(outcome => !CanReachIndexedReadFromEntry(flow!, outcome, overwrites));
                ImmutableArray<IOperation> coordinates = [.. indices.Select(ResolveProjectionValue)];
                var indexedReceiver = ResolveIndexedReceiver(ReadIndexedAccess(assignment.Target)!.Value.Receiver);
                var sequenceIndex = ReadSequenceIndex(indexedReceiver, coordinates);
                mutations.Add(new IndexedMutation(coordinates, assignment.Value, analysis, replacesPrevious, sequenceIndex));
            }
        }

        return mutations.Count == 0 ? input : input.WithIndexedMutations(mutations.ToImmutable());
    }

    private long? ReadSequenceIndex(IOperation receiver, ImmutableArray<IOperation> coordinates)
    {
        if (coordinates.Length == 1)
        {
            return ReadIntegralIndex(coordinates[0].ConstantValue.Value);
        }

        if (ResolveProjectionValue(receiver) is not IArrayCreationOperation array
            || array.DimensionSizes.Length != coordinates.Length)
        {
            return null;
        }

        var position = 0L;
        for (var dimension = 0; dimension < coordinates.Length; dimension++)
        {
            if (ReadIntegralIndex(array.DimensionSizes[dimension].ConstantValue.Value) is not long size
                || ReadIntegralIndex(coordinates[dimension].ConstantValue.Value) is not long coordinate)
            {
                return null;
            }

            if (coordinate < 0 || coordinate >= size)
            {
                return -1;
            }

            position = (position * size) + coordinate;
        }

        return position;
    }

    private static bool CanReachRetainedValue(ControlFlowGraph? flow, IAssignmentOperation assignment, IOperation outcome,
        Lazy<ILookup<BasicBlock, int>> overwrites, IOperation? sequenceRead)
    {
        if (CanReachIndexedRead(flow, assignment, outcome, overwrites))
        {
            return true;
        }

        return flow is null && sequenceRead is null && assignment.Syntax.Ancestors().OfType<FinallyClauseSyntax>()
            .Any(clause => clause.Parent!.Span.Contains(outcome.Syntax.Span));
    }

    private bool IsDefiniteIndexedStore(IAssignmentOperation assignment, IParameterSymbol receiver)
    {
        var replacement = UnwrapPreservingConversions(assignment.Value);
        return assignment is ISimpleAssignmentOperation && !assignment.Value.DescendantsAndSelf().Any(value =>
            ReadIndexedAccess(value) is { } cell && IsIndexedReceiver(cell.Receiver, receiver) && CarriesIndexedPayload(value, assignment.Value)
            && (value != replacement || CheckKnownIndexedValues(value, cell, IsNonScalarValue) != false));

        static bool IsNonScalarValue(DomainCollectionProtection analysis, IOperation value)
        {
            var resolved = analysis.ResolveProjectionValue(value);
            return resolved.ConstantValue is not { HasValue: true, Value: null }
                && !IsScalar(UnwrapNullableType(resolved.Type!));
        }
    }

    private static bool CarriesIndexedPayload(IOperation read, IOperation result)
    {
        for (var operation = read; operation != result.Parent; operation = operation.Parent!)
        {
            if (operation is IAssignmentOperation || operation is IIsPatternOperation pattern
                && pattern.Pattern.Syntax.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any())
            {
                return true;
            }

            if (operation.Type is { } type && IsScalar(UnwrapNullableType(type)))
            {
                return false;
            }
        }

        return true;
    }

    private bool? ExposesCopiedIndexedElements(IOperation source)
    {
        if (ReadProjectedIndexedSnapshot(source) is not { Stages.Length: > 0 } snapshot)
        {
            return null;
        }

        return ExposesIndexedSnapshot(snapshot.Elements, snapshot.Stages, Enumerable.Range(0, snapshot.Elements.Count));
    }

    private bool ExposesIndexedSnapshot(List<IOperation> elements, ImmutableArray<IndexedMutation>[] stages, IEnumerable<int> indices)
    {
        return indices.SelectMany(index => ReadIndexedElementAlternatives(index, elements[index], stages))
            .Any(candidate => candidate.Analysis.ExposesUnprotectedCollection(candidate.Value));
    }

    private (List<IOperation> Elements, ImmutableArray<IndexedMutation>[] Stages, bool TracksContents)? ReadProjectedIndexedSnapshot(
        IOperation source, bool afterReturn = false)
    {
        return projectedInputs.Count != 0 && ResolveIndexedReceiver(source) is IParameterReferenceOperation parameter
            && projectedInputs.ContainsKey(parameter.Parameter) ? ReadIndexedSequenceSnapshot(source, afterReturn) : null;
    }
}
