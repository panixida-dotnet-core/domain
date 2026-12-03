using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool ExposesPositionalElement(IPropertyReferenceOperation access, ITypeSymbol? filterType = null)
    {
        var index = access.Arguments[0].Value;
        var instance = ResolveIndexedReceiver(access.Instance!);
        var isList = types.IsListType(access.Property.ContainingType);
        if (isList
            && ExposesChangedIndexedElement(access, instance, [index], (analysis, value) => analysis.ExposesIndexedValue(value, filterType)) is bool written)
        {
            return written;
        }

        return isList
            ? ExposesIndexedReceiverElement(instance, access, filterType, ExposesSource)
            : ExposesSource(this, ResolveProjectionSource(instance));

        bool ExposesSource(DomainCollectionProtection analysis, IOperation receiver) =>
            analysis.ExposesPositionalSourceElement(receiver, index, access, filterType);
    }

    private bool ExposesPositionalSourceElement(IOperation receiver, IOperation index, IPropertyReferenceOperation access, ITypeSymbol? filterType)
    {
        return ReadPositionalInputs(receiver) is { } elements
            ? SelectIndexedElements(elements, index).Any(element => element.ExposesCollection(filterType))
            : ExposesIndexedValueType(access, filterType) || ExposesFlattenedValues(receiver, filterType);
    }

    private bool ExposesArrayElement(IArrayElementReferenceOperation access, ITypeSymbol? filterType = null)
    {
        var instance = ResolveIndexedReceiver(access.ArrayReference);
        if (ExposesChangedIndexedElement(access, instance, access.Indices, (analysis, value) => analysis.ExposesIndexedValue(value, filterType)) is bool written)
        {
            return written;
        }

        return ExposesIndexedReceiverElement(instance, access, filterType,
            (analysis, source) => analysis.ExposesArraySourceElement(source, access, filterType));
    }

    private bool ExposesIndexedReceiverElement(IOperation receiver, IOperation access, ITypeSymbol? filterType,
        Func<DomainCollectionProtection, IOperation, bool> exposesSource, bool unknownContentsMayExpose = true,
        HashSet<IOperation>? visitedChoices = null)
    {
        var (resolved, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionValue(receiver));
        if (unknownContents)
        {
            return unknownContentsMayExpose && (filterType is null
                || (types.HasErasedType(filterType) || HasUnprotectedType(filterType)) && ReadTypeFilterMatch(access, filterType) != false);
        }

        var source = ResolveProjectionValue(resolved);
        var taskResults = ReadTaskResults(source);
        if (taskResults.Length > 0)
        {
            return taskResults.Any(result => ExposesAlternative(result.Analysis, result.Value));
        }

        if (source is IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation)
        {
            visitedChoices ??= [];
            return visitedChoices.Add(source) && ReadValueAlternatives(source, ReadProjectionConstant).Any(value => ExposesAlternative(this, value));
        }

        return source switch
        {
            IPropertyReferenceOperation property => ExposesPropertySource(property),
            IFieldReferenceOperation { Field.CorrespondingTupleField: not null } field =>
                ReadTupleFieldValues(field).Any(payload => ExposesAlternative(payload.Analysis, payload.Value)),
            _ => exposesSource(this, source)
        };

        bool ExposesPropertySource(IPropertyReferenceOperation property)
        {
            var values = ReadKnownPropertyValues(property).ToArray();
            return values.Length == 0 ? exposesSource(this, property) : values.Any(value => ExposesAlternative(this, value));
        }

        bool ExposesAlternative(DomainCollectionProtection analysis, IOperation? value) => value is null
            ? ExposesIndexedValueType(access, filterType)
            : analysis.ExposesIndexedReceiverElement(value, access, filterType, exposesSource, unknownContentsMayExpose, visitedChoices);
    }

    private bool ExposesArraySourceElement(IOperation source, IArrayElementReferenceOperation access, ITypeSymbol? filterType)
    {
        if (source is IArrayCreationOperation creation)
        {
            return creation.Initializer is { } initializer && ReadArrayInitializerElements(initializer, access.Indices, 0).Any(ExposesValue);
        }

        if (GetCollectionExpression(source) is { } literal)
        {
            return literal.Elements.Any(element => element is ISpreadOperation)
                ? ExposesFlattenedValues(literal, filterType)
                : SelectIndexedElements(literal.Elements, access.Indices[0]).Any(ExposesValue);
        }

        if (source is IInvocationOperation invocation && IsCollectionCopy(invocation.TargetMethod))
        {
            return ReadPositionalInputs(invocation) is { } elements
                ? SelectIndexedElements(elements, access.Indices[0]).Any(element => element.ExposesCollection(filterType))
                : ExposesIndexedValueType(access, filterType) || ExposesFlattenedValues(GetCollectionCopySource(invocation), filterType);
        }

        return ExposesIndexedValueType(access, filterType);

        bool ExposesValue(IOperation value) => ExposesIndexedValue(value, filterType);
    }

    private bool ExposesIndexedValueType(IOperation access, ITypeSymbol? filterType) => HasUnprotectedType(access.Type)
        && (filterType is null || ReadTypeFilterMatch(access, filterType) != false);

    private bool ExposesIndexedValue(IOperation value, ITypeSymbol? filterType) => filterType is null
        ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType);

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

    private bool HasUntrackedIndexedReceiverUse(IParameterSymbol receiver, IAnonymousFunctionOperation selector, IOperation? sequenceRead = null)
    {
        return selector.Body.Descendants().Where(reference => reference is IParameterReferenceOperation or ILocalReferenceOperation)
            .Any(reference => ResolveIndexedReceiver(reference, selector) is IParameterReferenceOperation resolved
                && SymbolEqualityComparer.Default.Equals(resolved.Parameter, receiver) && !IsTrackedIndexedReceiverUse(reference, selector, sequenceRead))
            || selector.Syntax.DescendantNodes().Any(node => node is RefExpressionSyntax or ArgumentSyntax { RefKindKeyword.RawKind: not 0 });
    }

    private bool IsTrackedIndexedReceiverUse(IOperation reference, IAnonymousFunctionOperation selector, IOperation? sequenceRead)
    {
        if (reference == sequenceRead)
        {
            return true;
        }

        if (FindEnclosingSelector(reference) != selector)
        {
            return false;
        }

        IOperation value = reference;
        while (value.Parent is IConversionOperation conversion && PreservesValue(conversion))
        {
            value = conversion;
        }

        var use = value.Parent!;
        if (ReadIndexedAccess(use)?.Receiver == value)
        {
            return sequenceRead is null || !IsUnsupportedIndexedWrite(use);
        }

        return use is IReturnOperation
            || IsIndexedReceiverMetadataRead(use)
            || (sequenceRead is not null && IsDictionarySequenceArgument(use))
            || (use is IVariableInitializerOperation initializer
                && IsStableIndexedAlias(((IVariableDeclaratorOperation)initializer.Parent!).Symbol, selector.Body));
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

    private bool IsDictionarySequenceArgument(IOperation operation)
    {
        return operation is IArgumentOperation { Parent: IInvocationOperation { TargetMethod.Name: RemoveRange or AddRange or SetItems } invocation }
            && types.IsImmutableCollectionType(invocation.TargetMethod.ContainingType)
            && invocation.TargetMethod.ContainingType.Arity == 2;
    }

    private bool IsIndexedReceiverMetadataRead(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation property when property.Property.ContainingType.SpecialType == SpecialType.System_Array =>
                property.Property.Name is nameof(Array.Length) or nameof(Array.LongLength) or nameof(Array.Rank),
            IPropertyReferenceOperation property => property.Property.Name == nameof(List<>.Count)
                && types.IsListType(property.Property.ContainingType),
            IInvocationOperation { TargetMethod.ContainingType.SpecialType: SpecialType.System_Array } invocation =>
                invocation.TargetMethod.Name is nameof(Array.GetLength) or nameof(Array.GetLongLength)
                    or nameof(Array.GetLowerBound) or nameof(Array.GetUpperBound),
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

    private IEnumerable<IOperation> ReadArrayInitializerElements(
        IArrayInitializerOperation initializer, ImmutableArray<IOperation> indices, int dimension)
    {
        return SelectIndexedElements(initializer.ElementValues, indices[dimension]).SelectMany(element =>
            element is IArrayInitializerOperation nested && dimension + 1 < indices.Length
                ? ReadArrayInitializerElements(nested, indices, dimension + 1) : [element]);
    }

    private IEnumerable<T> SelectIndexedElements<T>(IReadOnlyList<T> values, IOperation index)
    {
        index = ResolveProjectionValue(index);
        if (!index.ConstantValue.HasValue)
        {
            return ReadIndexPosition(index, values.Count) is long known ? SelectPosition(values, known) : values;
        }

        return SelectPosition(values, ReadIntegralIndex(index.ConstantValue.Value) ?? -1);
    }

    private static long? ReadIntegralIndex(object? constant)
    {
        return constant switch
        {
            int value => (long)value,
            uint value => value,
            long value => value,
            ulong value when value <= long.MaxValue => (long)value,
            _ => null
        };
    }

    private static IEnumerable<T> SelectPosition<T>(IReadOnlyList<T> values, long position)
    {
        return position >= 0 && position < values.Count ? [values[(int)position]] : [];
    }
}
