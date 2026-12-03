using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool IsListIndexer(IPropertySymbol property)
    {
        var type = property.ContainingType;
        return property.IsIndexer && type.Arity == 1 && property.Parameters.Length == 1
            && property.OriginalDefinition.Parameters[0].Type.SpecialType == SpecialType.System_Int32
            && (types.IsImmutableCollectionType(type) || types.IsListType(type)
                || types.IsReadOnlyWrapper(type) || types.IsReadOnlyCollectionInterface(type));
    }

    private List<IOperation>? ReadListElements(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source.Type is INamedTypeSymbol immutableType && types.IsImmutableCollectionType(immutableType))
        {
            if (immutableType.Name is not ("ImmutableArray" or "ImmutableList" or "ImmutableQueue" or "ImmutableStack"))
            {
                return null;
            }

            var values = ReadIndexedElements(source, immutableType);
            if (immutableType.Name == "ImmutableStack")
            {
                values?.Reverse();
            }

            return values;
        }

        if (GetCollectionExpression(source) is { } literal && literal.Elements.All(element => element is not ISpreadOperation))
        {
            return [.. literal.Elements];
        }

        return source switch
        {
            IConversionOperation { OperatorMethod: null } conversion => ReadListElements(conversion.Operand),
            IArrayCreationOperation { Initializer: { } initializer } => [.. ReadArrayElements(initializer)],
            IInvocationOperation invocation => ReadListInvocationElements(invocation),
            IObjectCreationOperation creation when types.HasIndexedConstructor(creation.Type!) => ReadListConstructorElements(creation),
            _ => null
        };
    }

    private static IEnumerable<IOperation> ReadArrayElements(IArrayInitializerOperation initializer)
    {
        return initializer.ElementValues.SelectMany(value => value is IArrayInitializerOperation row ? ReadArrayElements(row) : [value]);
    }

    private List<IOperation>? ReadListInvocationElements(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (types.IsEmptySequenceFactory(method))
        {
            return [];
        }

        if (types.IsEnumerableRepeat(method))
        {
            return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) switch
            {
                <= 0 => [],
                1 => [GetArgument(invocation, 0)],
                _ => null
            };
        }

        if (types.IsEnumerableProjection(method))
        {
            return ReadProjectionElements(invocation);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ReadAddedElements(invocation);
        }

        if (types.IsEnumerableElementPreserving(method))
        {
            return ReadOrderedElements(invocation);
        }

        if (types.IsEnumerableSelection(method))
        {
            return method.Name == nameof(Enumerable.OfType)
                ? ReadTypeFilteredElements(invocation)
                : ReadPartitionElements(invocation);
        }

        if (IsCollectionCopy(method))
        {
            return ReadCollectionCopy(invocation);
        }

        if (types.IsEnumerableWhere(method))
        {
            return ReadConstantPredicate(GetArgument(invocation, 1)) switch
            {
                true => ReadListElements(GetArgument(invocation, 0)),
                false => [],
                _ => null
            };
        }

        return IsReadOnlyWrapperFactory(method)
            ? ReadListElements(invocation.Instance ?? invocation.Arguments[0].Value)
            : null;
    }

    private List<IOperation>? ReadOrderedElements(IInvocationOperation invocation)
    {
        var name = invocation.TargetMethod.Name;
        if (name is nameof(Enumerable.Distinct) or "DistinctBy")
        {
            return ReadDistinctElements(invocation);
        }

        if (name is not ("AsEnumerable" or "Cast" or Reverse))
        {
            return null;
        }

        var elements = ReadListElements(GetArgument(invocation, 0));
        if (name == Reverse)
        {
            elements?.Reverse();
        }

        return elements;
    }

    private List<IOperation>? ReadDistinctElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements)
        {
            return null;
        }

        if (elements.Count <= 1)
        {
            return elements;
        }

        return HasConstantDistinctKey(invocation) ? [elements[0]] : null;
    }

    private bool HasConstantDistinctKey(IInvocationOperation invocation)
    {
        return invocation.TargetMethod.Name == "DistinctBy" && UsesDefaultDistinctComparer(invocation)
            && ReadConstantSelector(GetArgument(invocation, 1)).HasValue;
    }

    private bool UsesDefaultDistinctComparer(IInvocationOperation invocation)
    {
        if (invocation.Arguments.Length == 2)
        {
            return true;
        }

        var comparer = UnwrapPreservingConversions(GetArgument(invocation, 2));
        return comparer.ConstantValue is { HasValue: true, Value: null }
            || (comparer is IPropertyReferenceOperation property && types.IsDefaultComparer(property.Property));
    }

    private bool ExposesPreservedElements(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name != "DistinctBy")
        {
            return ExposesCopiedElements(source);
        }

        return ExposesDistinctIndexedElements(invocation, source) ?? (ReadDistinctElements(invocation) is { } elements
            ? elements.Any(ExposesUnprotectedCollection) : ExposesCopiedElements(source));
    }

    private bool? ExposesDistinctIndexedElements(IInvocationOperation invocation, IOperation source)
    {
        var reversed = false;
        while (UnwrapPreservingConversions(source) is IInvocationOperation wrapper
            && wrapper.TargetMethod.Name is "AsEnumerable" or "Cast" or Reverse
            && types.IsEnumerableElementPreserving(wrapper.TargetMethod))
        {
            reversed ^= wrapper.TargetMethod.Name == Reverse;
            source = GetArgument(wrapper, 0);
        }

        if (ReadProjectedIndexedSnapshot(source) is not { Stages.Length: > 0 } snapshot)
        {
            return null;
        }

        var indices = Enumerable.Range(0, snapshot.Elements.Count);
        if (snapshot.TracksContents && HasConstantDistinctKey(invocation))
        {
            indices = reversed ? indices.Reverse().Take(1) : indices.Take(1);
        }

        return ExposesIndexedSnapshot(snapshot.Elements, snapshot.Stages, indices);
    }

    private List<IOperation>? ReadPartitionElements(IInvocationOperation invocation)
    {
        if (IsEmptyPartition(invocation))
        {
            return [];
        }

        if (ReadRepeatedSequence(invocation) is { } repeated)
        {
            return repeated.Count switch
            {
                0 => [],
                1 => [repeated.Element],
                _ => null
            };
        }

        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements
            || ReadPartitionRange(invocation, elements.Count) is not { } range)
        {
            return null;
        }

        var (start, length) = range;
        return elements.GetRange(start, length);
    }

    private static bool IsEmptyPartition(IInvocationOperation invocation)
    {
        return GetArgument(invocation, 1).ConstantValue.Value is int count && count <= 0
            && invocation.TargetMethod.Name is nameof(Enumerable.Take) or "TakeLast";
    }

    private (IOperation Element, int Count)? ReadRepeatedSequence(IOperation source)
    {
        source = ResolveConditionalAccess(source);
        if (source is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadRepeatedSequence(conversion.Operand);
        }

        if (source is not IInvocationOperation invocation)
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (types.IsEnumerableRepeat(method))
        {
            return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) is int count
                ? (GetArgument(invocation, 0), Math.Max(0, count))
                : null;
        }

        if (types.IsEnumerableSelection(method) && method.Name != nameof(Enumerable.OfType)
            && ReadRepeatedSequence(GetArgument(invocation, 0)) is { } repeated
            && ReadPartitionRange(invocation, repeated.Count) is { } range)
        {
            return (repeated.Element, range.Count);
        }

        return null;
    }

    private static (int Start, int Count)? ReadPartitionRange(IInvocationOperation invocation, int length)
    {
        var bound = GetArgument(invocation, 1);
        if (bound.ConstantValue.Value is int count)
        {
            return GetPartitionRange(invocation.TargetMethod.Name, length, count);
        }

        if (bound is not IRangeOperation range)
        {
            return null;
        }

        var start = ReadRangeEndpoint(range.LeftOperand, length, defaultValue: 0);
        var end = ReadRangeEndpoint(range.RightOperand, length, defaultValue: length);
        return start is int first && end is int last ? (first, Math.Max(0, last - first)) : null;
    }

    private static int? ReadRangeEndpoint(IOperation? endpoint, int length, int defaultValue)
    {
        if (endpoint is null)
        {
            return defaultValue;
        }

        return ReadIndexPosition(endpoint, length) is long position
            ? (int)Math.Max(0L, Math.Min(length, position))
            : null;
    }

    private static long? ReadIndexPosition(IOperation index, int length)
    {
        var indexType = index.SemanticModel!.Compilation.GetTypeByMetadataName("System.Index");
        if (!SymbolEqualityComparer.Default.Equals(index.Type, indexType))
        {
            return null;
        }

        return index switch
        {
            IUnaryOperation { Operand.ConstantValue.Value: int distance } => length - (long)Math.Max(0, distance),
            IConversionOperation { Operand.ConstantValue.Value: int offset } => Math.Max(0, offset),
            IObjectCreationOperation creation => ReadIndexConstructor(creation, length),
            IPropertyReferenceOperation property when SymbolEqualityComparer.Default.Equals(property.Property.ContainingType, indexType) =>
                property.Property.Name == "Start" ? 0 : length,
            _ => null
        };
    }

    private static long? ReadIndexConstructor(IObjectCreationOperation creation, int length)
    {
        if (ReadRangeBound(creation.Arguments, ordinal: 0, defaultValue: 0) is not int offset)
        {
            return null;
        }

        var fromEnd = creation.Arguments.FirstOrDefault(argument => argument.Parameter!.Ordinal == 1);
        return fromEnd is null ? offset : fromEnd.Value.ConstantValue.Value switch
        {
            true => length - (long)offset,
            false => offset,
            _ => null
        };
    }

    private static (int Start, int Count) GetPartitionRange(string methodName, int length, int count)
    {
        count = Math.Min(Math.Max(count, 0), length);
        return methodName switch
        {
            nameof(Enumerable.Skip) => (count, length - count),
            nameof(Enumerable.Take) => (0, count),
            "SkipLast" => (0, length - count),
            _ => (length - count, count)
        };
    }

    private bool ExposesSelectedElements(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == nameof(Enumerable.OfType))
        {
            return ExposesTypeFilteredSource(source, UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]));
        }

        if (ReadRepeatedSequence(invocation) is { } repeated)
        {
            return repeated.Count != 0 && ExposesUnprotectedCollection(repeated.Element);
        }

        return ReadPartitionElements(invocation) is { } elements
            ? elements.Any(ExposesUnprotectedCollection)
            : ExposesCopiedElements(source);
    }

    private List<IOperation>? ReadListConstructorElements(IObjectCreationOperation creation)
    {
        var source = creation.Arguments.FirstOrDefault(argument => types.IsCollection(argument.Parameter!.Type));
        var elements = source is null ? [] : ReadListElements(source.Value);
        if (elements is null || creation.Initializer is null)
        {
            return elements;
        }

        foreach (var initializer in creation.Initializer.Initializers)
        {
            if (initializer is not IInvocationOperation { TargetMethod.Name: "Add", Arguments.Length: 1 } addition
                || !types.IsListType(addition.TargetMethod.ContainingType))
            {
                return null;
            }

            elements.Add(addition.Arguments[0].Value);
        }

        return elements;
    }

    private bool? ExposesListSearch(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name is not (nameof(List<>.Find) or nameof(List<>.FindLast)) || !types.IsListType(method.ContainingType))
        {
            return null;
        }

        var predicate = ReadConstantPredicate(GetArgument(invocation, 0));
        if (predicate == false)
        {
            return false;
        }

        var source = invocation.Instance!;
        if (ReadPositionalInputs(source) is not { } elements)
        {
            return ExposesCopiedElements(source);
        }

        if (predicate == true && elements.Count > 0)
        {
            var position = method.Name == nameof(List<>.Find) ? 0 : elements.Count - 1;
            return elements[position].ExposesCollection();
        }

        return elements.Any(element => element.ExposesCollection());
    }

    private bool ExposesEnumerableElement(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        var fallback = ReadEnumerableElementFallback(invocation);
        return ReadPositionalInputs(source) is { } elements
            ? SelectEnumerableElementInputs(invocation, elements, fallback).Any(element => element.ExposesCollection())
            : HasUnprotectedType(invocation.Type) || ExposesCopiedElements(source) || ExposesOptionalCollection(fallback);
    }

    private static IOperation? ReadEnumerableElementFallback(IInvocationOperation invocation) => invocation.Arguments.FirstOrDefault(argument =>
        argument.Parameter is { Ordinal: > 0, OriginalDefinition.Type: ITypeParameterSymbol })?.Value;

    private IEnumerable<ProjectionInput> SelectEnumerableElementInputs(IInvocationOperation invocation, List<ProjectionInput> elements,
        IOperation? fallback)
    {
        var name = invocation.TargetMethod.Name;
        if (name is "ElementAt" or "ElementAtOrDefault")
        {
            return SelectIndexedElements(elements, GetArgument(invocation, 1));
        }

        if (invocation.Arguments.Length > (fallback is null ? 1 : 2))
        {
            return fallback is null ? elements : elements.Append(CreateExactProjectionInput(fallback));
        }

        if (elements.Count == 0)
        {
            return fallback is null ? [] : [CreateExactProjectionInput(fallback)];
        }

        if (name is "Single" or "SingleOrDefault" && elements.Count != 1)
        {
            return [];
        }

        var position = name is "Last" or "LastOrDefault" ? elements.Count - 1 : 0;
        return [elements[position]];
    }

    private bool ExposesOptionalCollection(IOperation? operation)
    {
        return operation is not null && ExposesUnprotectedCollection(operation);
    }
}
