using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool? CheckKnownIndexedValues(IOperation access, (IOperation Receiver, ImmutableArray<IOperation> Indices) cell,
        Func<DomainCollectionProtection, IOperation, bool> matches)
    {
        var receiver = ResolveIndexedReceiver(cell.Receiver);
        if (ExposesChangedIndexedElement(access, receiver, cell.Indices, matches) is bool written)
        {
            return written;
        }

        return ResolveProjectionValue(receiver) switch
        {
            IArrayCreationOperation { Initializer: { } initializer } =>
                ReadArrayInitializerElements(initializer, cell.Indices, 0).Any(value => matches(this, value)),
            IObjectCreationOperation creation when types.IsListType(creation.Constructor!.ContainingType)
                && ReadListConstructorElements(creation) is { } values => SelectIndexedElements(values, cell.Indices[0]).Any(value => matches(this, value)),
            _ => null
        };
    }

    private bool? ExposesChangedIndexedElement(IOperation access, IOperation instance, ImmutableArray<IOperation> indices,
        Func<DomainCollectionProtection, IOperation, bool> matches)
    {
        var current = ExposesWrittenIndexedElement(access, instance, indices, matches);
        if (current is not null)
        {
            return current;
        }

        foreach (var mutations in ReadIndexedReceiverInputs(instance).SelectMany(input => input.IndexedMutations.Reverse()))
        {
            if (mutations.Any(write => MatchIndices(indices, write.Indices) != false && matches(write.Analysis, write.Value)))
            {
                return true;
            }

            if (mutations.Any(write => write.ReplacesPreviousValue && MatchIndices(indices, write.Indices) == true))
            {
                return false;
            }
        }

        return null;
    }

    private IEnumerable<ProjectionInput> ReadIndexedReceiverInputs(IOperation instance)
    {
        for (var receiver = instance; receiver is IParameterReferenceOperation parameter
            && projectedInputs.TryGetValue(parameter.Parameter, out var input); receiver = input.Value!)
        {
            yield return input;
        }
    }

    private bool? ExposesWrittenIndexedElement(IOperation access, IOperation instance, ImmutableArray<IOperation> indices,
        Func<DomainCollectionProtection, IOperation, bool> matches)
    {
        if (instance is not IParameterReferenceOperation receiver
            || FindEnclosingSelector(access) is not { } selector)
        {
            return null;
        }

        var assignments = selector.Body.Descendants().OfType<IAssignmentOperation>()
            .Where(assignment => FindEnclosingSelector(assignment) == selector)
            .Select(assignment => (Assignment: assignment, Match: MatchIndexedWrite(indices, receiver, assignment)))
            .Where(write => write.Match != false).ToArray();
        var flow = new Lazy<ControlFlowGraph?>(() => ReadSelectorFlow(selector));
        var trackedReceiver = new Lazy<bool>(() => !HasUntrackedIndexedReceiverUse(receiver.Parameter, selector));
        var overwrites = new Lazy<ILookup<BasicBlock, int>>(() =>
        {
            var definite = projectedInputs.GetValueOrDefault(receiver.Parameter)?.IsExact == true && trackedReceiver.Value
                ? assignments.Where(write => write.Match == true && write.Assignment is ISimpleAssignmentOperation).Select(write => write.Assignment)
                : [];
            return definite.SelectMany(assignment => FindFlowPositions(flow.Value!, assignment))
                .ToLookup(position => position.Block, position => position.Index);
        });

        var initiallyNonNull = new Lazy<bool>(() => HasNonNullIndexedCell(receiver.Parameter, indices, selector,
            assignments.Select(write => write.Assignment)));

        var reachingWrites = assignments.Where(write => !activeIndexedAssignments.Contains(write.Assignment)
                && CanReachIndexedRead(flow.Value, write.Assignment, access, overwrites)
                && (write.Match != true || write.Assignment is not ICoalesceAssignmentOperation || !initiallyNonNull.Value))
            .OrderByDescending(write => IsImmediateIndexedReplacement(write.Assignment, access));

        foreach (var (assignment, match) in reachingWrites)
        {
            var analysis = new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments.Add(assignment));
            var exposes = matches(analysis, assignment.Value);
            if (exposes || (match == true && IsImmediateIndexedReplacement(assignment, access) && trackedReceiver.Value))
            {
                return exposes;
            }
        }

        return assignments.Length != 0 && flow.Value is { } graph && !CanReachIndexedReadFromEntry(graph, access, overwrites)
            ? false : null;
    }

    private bool HasNonNullIndexedCell(IParameterSymbol receiver, ImmutableArray<IOperation> indices,
        IAnonymousFunctionOperation selector, IEnumerable<IAssignmentOperation> assignments, IOperation? sequenceRead = null)
    {
        return HasNonNullIndexedInitializer(receiver, indices, selector, sequenceRead)
            && assignments.All(assignment => assignment is ICoalesceAssignmentOperation || IsKnownNonNull(assignment.Value));
    }

    private bool HasNonNullIndexedInitializer(IParameterSymbol receiver, ImmutableArray<IOperation> indices,
        IAnonymousFunctionOperation selector, IOperation? sequenceRead)
    {
        if (projectedInputs.GetValueOrDefault(receiver)?.Value is not { } value)
        {
            return false;
        }

        var source = ResolveProjectionValue(value);
        var invocation = (IInvocationOperation)selector.Parent!.Parent!.Parent!;
        if (ReadUnfilteredInitializerSource(invocation) is not IArrayCreationOperation { Initializer: { } input }
            || !input.ElementValues.Any(element => ReferenceEquals(UnwrapPreservingConversions(element), source))
            || HasUntrackedIndexedReceiverUse(receiver, selector, sequenceRead))
        {
            return false;
        }

        IEnumerable<IOperation>? elements = source switch
        {
            IArrayCreationOperation { Initializer: { } initializer } => ReadArrayInitializerElements(initializer, indices, 0),
            IObjectCreationOperation creation when types.IsListType(creation.Constructor!.ContainingType)
                && ReadListConstructorElements(creation) is { } values => SelectIndexedElements(values, indices[0]),
            _ => null
        };
        return elements?.All(IsKnownNonNull) == true;
    }

    private static bool IsUnsupportedIndexedWrite(IOperation cell)
    {
        while (cell.Parent is ITupleOperation tuple)
        {
            cell = tuple;
        }

        return cell.Parent switch
        {
            IIncrementOrDecrementOperation => true,
            IAssignmentOperation assignment => assignment.Target == cell
                && assignment is not (ISimpleAssignmentOperation or ICoalesceAssignmentOperation),
            _ => false
        };
    }

    private IOperation ReadUnfilteredInitializerSource(IInvocationOperation invocation)
    {
        var source = UnwrapPreservingConversions(GetArgument(invocation, 0));
        while (source is IInvocationOperation filter && types.IsEnumerableWhere(filter.TargetMethod)
            && ReadConstantPredicate(GetArgument(filter, 1)) == true)
        {
            source = UnwrapPreservingConversions(GetArgument(filter, 0));
        }

        return source;
    }

    private bool IsKnownNonNull(IOperation value)
    {
        value = ResolveProjectionValue(value);
        return value.ConstantValue.Value is not null || value is IArrayCreationOperation
            || (value is IObjectCreationOperation creation && creation.Type!.IsReferenceType);
    }

    private bool? MatchIndexedWrite(ImmutableArray<IOperation> indices, IParameterReferenceOperation receiver, IAssignmentOperation assignment)
    {
        var written = ReadIndexedWriteIndices(receiver.Parameter, assignment);
        return written.IsEmpty ? false : MatchIndices(indices, written);
    }

    private ImmutableArray<IOperation> ReadIndexedWriteIndices(IParameterSymbol receiver, IAssignmentOperation assignment)
    {
        return ReadIndexedAccess(assignment.Target) is { } target && IsIndexedReceiver(target.Receiver, receiver)
            ? target.Indices : [];
    }

    private static bool IsIndexedReceiver(IOperation instance, IParameterSymbol receiver)
    {
        return ResolveIndexedReceiver(instance) is IParameterReferenceOperation parameter
            && SymbolEqualityComparer.Default.Equals(parameter.Parameter, receiver);
    }

    private (IOperation Receiver, ImmutableArray<IOperation> Indices)? ReadIndexedAccess(IOperation operation)
    {
        return operation switch
        {
            IArrayElementReferenceOperation array => (array.ArrayReference, array.Indices),
            IPropertyReferenceOperation { Property.IsIndexer: true } property when types.IsListType(property.Property.ContainingType) =>
                (property.Instance!, [property.Arguments[0].Value]),
            _ => null
        };
    }

    private bool? MatchIndices(ImmutableArray<IOperation> left, ImmutableArray<IOperation> right)
    {
        var known = true;
        foreach (var (read, written) in left.Zip(right, (read, written) => (read, written)))
        {
            var readIndex = ReadIntegralIndex(ResolveProjectionValue(read).ConstantValue.Value);
            var writtenIndex = ReadIntegralIndex(ResolveProjectionValue(written).ConstantValue.Value);
            if (readIndex is not long readPosition || writtenIndex is not long writtenPosition)
            {
                known = false;
            }
            else if (readPosition != writtenPosition)
            {
                return false;
            }
        }

        return known ? true : null;
    }
}
