using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static readonly HashSet<string> ListQueryMethods = new(StringComparer.Ordinal)
    {
        nameof(List<>.BinarySearch), nameof(List<>.Contains), nameof(List<>.Exists), nameof(List<>.FindIndex),
        nameof(List<>.FindLastIndex), nameof(List<>.IndexOf), nameof(List<>.LastIndexOf), nameof(List<>.TrueForAll)
    };

    private bool ExposesCopiedElements(IOperation source) => WithExposureResults().ReadCopiedElements(source);

    internal bool CanWrapListReturn(IOperation source, ITypeSymbol elementType)
    {
        var (resolved, unknownContents) = ResolveCopiedElementsLocal(source);
        return !unknownContents && (!types.HasErasedType(elementType) || resolved is IObjectCreationOperation
            || GetCollectionExpression(resolved) is not null) && !ExposesCopiedElements(resolved);
    }

    private bool ReadCopiedElements(IOperation source)
    {
        if (ExposesCopiedIndexedElements(source) is { } exposesIndexed)
        {
            return exposesIndexed;
        }

        var (resolved, unknownContents) = ResolveCopiedElementsLocal(ResolveProjectionSource(source));
        return unknownContents || ReadExposure(resolved, elementsOnly: true, CheckCopiedElements);
    }

    private (IOperation Source, bool UnknownContents) ResolveCopiedElementsLocal(IOperation source)
    {
        var unknownContents = false;
        var resolved = ResolveStableMethodLocal(source, CanFollow);
        return (resolved, unknownContents);

        bool CanFollow(ILocalReferenceOperation local, IOperation scope)
        {
            unknownContents = MayHaveUnknownCopiedElements(local, scope);
            return !unknownContents;
        }
    }

    private bool MayHaveUnknownCopiedElements(ILocalReferenceOperation local, IOperation scope)
    {
        return types.GetCollectionElements(local.Type).Any(types.HasErasedType)
            && scope.Descendants().OfType<ILocalReferenceOperation>().Any(reference => reference != local
                && SymbolEqualityComparer.Default.Equals(reference.Local, local.Local)
                && (local.Parent is not IConditionalOperation || reference.Parent != local.Parent)
                && MayChangeCopiedElements(reference));
    }

    private bool MayChangeCopiedElements(ILocalReferenceOperation reference) =>
        IsSelectorValueMutation(reference) || !types.IsImmutableCollectionType(reference.Local.Type)
        && ReadSelectorValueTarget(reference) == reference
        && !IsReadOnlyCollectionUse(reference);

    private bool IsReadOnlyCollectionUse(ILocalReferenceOperation reference)
    {
        IOperation value = reference;
        while (value.Parent is IConversionOperation conversion && PreservesValue(conversion))
        {
            value = conversion;
        }

        return value.Parent switch
        {
            IInvocationOperation invocation => IsReadOnlyWrapperFactory(invocation.TargetMethod) || IsCollectionCopy(invocation.TargetMethod)
                || types.IsListType(invocation.TargetMethod.ContainingType) && ListQueryMethods.Contains(invocation.TargetMethod.Name)
                || IsArrayGetValue(invocation.TargetMethod)
                || IsReadOnlyDictionaryQuery(invocation.TargetMethod),
            IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation invocation } =>
                types.IsEnumerableScalarQuery(invocation.TargetMethod) || IsReadOnlyWrapperFactory(invocation.TargetMethod)
                || invocation.Arguments.Length == 1 && (types.IsEnumerableCopy(invocation.TargetMethod)
                    || types.IsImmutableCollectionCopy(invocation.TargetMethod)),
            _ => false
        };
    }

    private bool IsReadOnlyDictionaryQuery(IMethodSymbol method) =>
        method.Name is nameof(Dictionary<,>.ContainsKey) or nameof(Dictionary<,>.ContainsValue) or nameof(Dictionary<,>.TryGetValue)
            && IsDictionaryType(method.ContainingType);

    private bool CheckCopiedElements(IOperation source)
    {
        var taskResults = ReadTaskResults(source);
        if (taskResults.Length > 0)
        {
            return taskResults.Any(result => result.Value is { } value ? result.Analysis.ExposesCopiedElements(value)
                : types.GetCollectionElements(source.Type).Any(types.ContainsUnprotectedCollection));
        }

        if (IsKnownEmpty(source))
        {
            return false;
        }

        if (GetCollectionExpression(source) is { } literal)
        {
            return literal.Elements.Any(ExposesCopiedElement);
        }

        if (source is IConversionOperation { IsImplicit: true } conversion && PreservesCollectionElements(conversion))
        {
            return ExposesCopiedElements(conversion.Operand);
        }

        if (source is IPropertyReferenceOperation property && ExposesPropertyElements(property) is bool exposes)
        {
            return exposes;
        }

        return source switch
        {
            IParameterReferenceOperation parameter when ReadPossibleProjectionSource(parameter) is { } possible =>
                ExposesCopiedElements(possible) || ExposesCollectionElements(parameter),
            IConditionalOperation conditional => ExposesCopiedElements(conditional.WhenTrue)
                || ExposesCopiedElements(conditional.WhenFalse!),
            ICoalesceOperation coalesce => ExposesCopiedElements(coalesce.Value) || ExposesCopiedElements(coalesce.WhenNull),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => ExposesCopiedElements(arm.Value)),
            IArrayCreationOperation { Initializer: { } initializer } =>
                ReadArrayElements(initializer).Any(ExposesUnprotectedCollection),
            IFieldReferenceOperation { Field.CorrespondingTupleField: not null } field => ExposesTupleFieldElements(field, filterType: null),
            IObjectCreationOperation { Type: { } type } creation when types.RetainsConstructorElements(type) =>
                ExposesCopiedConstructorElements(creation),
            IInvocationOperation invocation => ExposesCopiedInvocationElements(invocation),
            _ => ExposesCollectionElements(source)
        };
    }

    private bool ExposesCopiedInvocationElements(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (types.IsEmptySequenceFactory(method))
        {
            return false;
        }

        if (types.IsEnumerableRepeat(method))
        {
            return ExposesRepeatedElements(invocation, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableProjection(method))
        {
            return ExposesProjectedElements(invocation);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ExposesAddedElements(invocation, ExposesCopiedElements, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableWhere(method))
        {
            return ReadConstantPredicate(GetArgument(invocation, 1)) != false && ExposesCopiedElements(GetArgument(invocation, 0));
        }

        if (IsListFindAll(method))
        {
            return ExposesListFindAll(invocation);
        }

        if (types.IsEnumerableElementPreserving(method))
        {
            return ExposesPreservedElements(invocation);
        }

        if (types.IsEnumerableSelection(method))
        {
            return ExposesSelectedElements(invocation);
        }

        if (IsCollectionCopy(method))
        {
            return ExposesCopiedElements(GetCollectionCopySource(invocation));
        }

        if (IsMemorySlice(method))
        {
            return ExposesSliceElements(invocation);
        }

        if (types.IsMemoryProjection(method))
        {
            return ExposesMemoryProjectionElements(invocation);
        }

        return (invocation.Type is INamedTypeSymbol result && types.IsImmutableCollectionType(result))
            || IsReadOnlyWrapperFactory(method) || types.IsImmutableCollectionCopy(method)
                ? ExposesInvocation(invocation)
                : ExposesCollectionElements(invocation);
    }

    private bool ExposesCopiedConstructorElements(IObjectCreationOperation creation)
    {
        if (creation.Type is { } type && types.IsMemoryView(type) && ReadMemoryElements(creation) is { } elements)
        {
            return elements.Any(ExposesUnprotectedCollection);
        }

        return ExposesInitializer(creation.Initializer) || creation.Arguments.Any(argument =>
            argument.Parameter is { Type: var parameter } && types.IsCollection(parameter) && ExposesCopiedElements(argument.Value));
    }

    private bool ExposesCopiedElement(IOperation element)
    {
        return element is ISpreadOperation spread
            ? ExposesCopiedElements(spread.Operand)
            : ExposesUnprotectedCollection(element);
    }

    private bool ExposesInvocationElements(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (IsListFindAll(method))
        {
            return ExposesListFindAll(invocation);
        }

        if (types.IsEnumerableRepeat(method))
        {
            return ExposesRepeatedElements(invocation, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableProjection(method))
        {
            return ExposesProjectedElements(invocation);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ExposesAddedElements(invocation, ExposesCopiedElements, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableElementPreserving(method))
        {
            return ExposesPreservedElements(invocation);
        }

        if (types.IsEnumerableSelection(method))
        {
            return ExposesSelectedElements(invocation);
        }

        if (IsMemorySlice(method))
        {
            return ExposesSliceElements(invocation);
        }

        if (IsCollectionCopy(method))
        {
            return ExposesCopiedElements(GetCollectionCopySource(invocation));
        }

        if (types.IsMemoryProjection(method))
        {
            return ExposesMemoryProjectionElements(invocation);
        }

        return types.IsProtectedCollectionType(method.ReturnType) && ExposesInvocation(invocation);
    }

    private bool IsCollectionCopy(IMethodSymbol method)
    {
        return types.IsEnumerableCopy(method) || IsArrayClone(method)
            || method.Name == nameof(List<>.ToArray) && types.RetainsConstructorElements(method.ContainingType);
    }

    private static bool IsArrayClone(IMethodSymbol method) =>
        method.ContainingType.SpecialType == SpecialType.System_Array && method.Name == nameof(Array.Clone);

    private static IOperation GetCollectionCopySource(IInvocationOperation invocation)
    {
        return invocation.Instance ?? GetArgument(invocation, 0);
    }

    private List<IOperation>? ReadCollectionCopy(IInvocationOperation invocation)
    {
        var source = GetCollectionCopySource(invocation);
        return source.Type is { } type && types.IsMemoryView(type)
            ? ReadMemoryElements(source)
            : ReadListElements(source);
    }

    private bool? ExposesPropertyElements(IPropertyReferenceOperation property)
    {
        if (IsMemorySpan(property))
        {
            return ExposesCopiedElements(property.Instance!);
        }

        return ExposesKnownPropertyElements(property, filterType: null)
            ?? ReadDictionaryView(property)?.Any(ExposesUnprotectedCollection)
            ?? ExposesProjectedDictionaryView(property);
    }

    private bool? ExposesKnownPropertyElements(IPropertyReferenceOperation property, ITypeSymbol? filterType)
    {
        var values = ReadKnownPropertyValues(property).ToArray();
        return values.Length == 0 ? null : values.Any(value => value is null
            ? types.GetCollectionElements(property.Type).Any(element => ExposesOpaqueProjection(property, element, filterType))
            : ExposesFlattenedValues(value, filterType));
    }

    private bool ExposesTupleFieldElements(IFieldReferenceOperation field, ITypeSymbol? filterType)
    {
        return ReadTupleFieldValues(field).Any(payload => payload.Value is { } value
            ? payload.Analysis.ExposesFlattenedValues(value, filterType)
            : types.GetCollectionElements(field.Type).Any(element => ExposesOpaqueProjection(field, element, filterType)));
    }

    private bool IsMemorySpan(IPropertyReferenceOperation property)
    {
        return property.Property.Name == nameof(ReadOnlyMemory<>.Span) && types.IsMemoryView(property.Property.ContainingType);
    }

    private bool ExposesElement(IOperation element)
    {
        return element is ISpreadOperation spread
            ? ExposesCollectionElements(spread.Operand)
            : ExposesUnprotectedCollection(element);
    }
}
