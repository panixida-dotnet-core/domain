using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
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

    private bool ExposesArrayElement(IArrayElementReferenceOperation access, ITypeSymbol? filterType = null) =>
        ExposesArrayElement(access, access.ArrayReference, access.Indices, filterType);

    private bool ExposesArrayElement(IOperation access, IOperation receiver, ImmutableArray<IOperation> indices, ITypeSymbol? filterType)
    {
        var instance = ResolveIndexedReceiver(receiver);
        if (ExposesChangedIndexedElement(access, instance, indices, (analysis, value) => analysis.ExposesIndexedValue(value, filterType)) is bool written)
        {
            return written;
        }

        return ExposesIndexedReceiverElement(instance, access, filterType,
            (analysis, source) => analysis.ExposesArraySourceElement(source, access, indices, filterType));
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

    private bool ExposesArraySourceElement(IOperation source, IOperation access, ImmutableArray<IOperation> indices, ITypeSymbol? filterType)
    {
        var array = source.Type as IArrayTypeSymbol;
        if (array is not null && array.Rank != indices.Length)
        {
            return false;
        }

        if (source is IArrayCreationOperation creation)
        {
            return creation.Initializer is { } initializer && ReadArrayInitializerElements(initializer, indices, 0).Any(ExposesValue);
        }

        if (GetCollectionExpression(source) is { } literal)
        {
            return literal.Elements.Any(element => element is ISpreadOperation)
                ? ExposesFlattenedValues(literal, filterType)
                : SelectIndexedElements(literal.Elements, indices[0]).Any(ExposesValue);
        }

        if (source is IInvocationOperation invocation
            && (IsCollectionCopy(invocation.TargetMethod) || (array is not null && types.IsSequenceProjection(invocation.TargetMethod))))
        {
            return ExposesArrayInvocationElement(invocation, access, indices[0], filterType);
        }

        return ExposesIndexedValueType(access, filterType)
            || (access is IInvocationOperation && array is not null && ExposesOpaqueProjection(source, array.ElementType, filterType));

        bool ExposesValue(IOperation value) => ExposesIndexedValue(value, filterType);
    }

    private bool ExposesArrayInvocationElement(IInvocationOperation invocation, IOperation access, IOperation index, ITypeSymbol? filterType)
    {
        return ReadPositionalInputs(invocation) is { } elements
            ? SelectIndexedElements(elements, index).Any(element => element.ExposesCollection(filterType))
            : ExposesIndexedValueType(access, filterType) || ExposesFlattenedValues(invocation, filterType);
    }

    private bool ExposesIndexedValueType(IOperation access, ITypeSymbol? filterType) => HasUnprotectedType(access.Type)
        && (filterType is null || ReadTypeFilterMatch(access, filterType) != false);

    private bool ExposesIndexedValue(IOperation value, ITypeSymbol? filterType) => filterType is null
        ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType);
}
