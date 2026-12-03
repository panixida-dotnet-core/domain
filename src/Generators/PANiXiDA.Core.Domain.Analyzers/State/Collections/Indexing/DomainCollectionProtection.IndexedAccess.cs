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
}
