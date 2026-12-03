using System.Collections.Immutable;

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
            if (immutableType.Name is not (nameof(ImmutableArray<>) or nameof(ImmutableList<>) or nameof(ImmutableQueue<>) or nameof(ImmutableStack<>)))
            {
                return null;
            }

            var values = ReadIndexedElements(source, immutableType);
            if (immutableType.Name == nameof(ImmutableStack<>))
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
            if (initializer is not IInvocationOperation { TargetMethod.Name: nameof(List<>.Add), Arguments.Length: 1 } addition
                || !types.IsListType(addition.TargetMethod.ContainingType))
            {
                return null;
            }

            elements.Add(addition.Arguments[0].Value);
        }

        return elements;
    }
}
