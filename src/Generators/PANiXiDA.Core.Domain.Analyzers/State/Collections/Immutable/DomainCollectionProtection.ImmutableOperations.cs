using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool? ExposesImmutableInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (!types.IsImmutableCollectionType(method.ContainingType))
        {
            return null;
        }

        if (method.Name == nameof(ImmutableList<>.Clear))
        {
            return types.ContainsMutableCollection(method.ReturnType);
        }

        if (method.Name is nameof(ImmutableStack<>.Peek) or nameof(ImmutableStack<>.PeekRef))
        {
            return ExposesImmutablePeek(invocation);
        }

        if (ImmutableMethodsRetainingElements.Contains(method.Name))
        {
            return types.ContainsMutableCollection(method.ReturnType)
                || (method.Name is not (nameof(ImmutableList<>.Sort) or Reverse) && invocation.Arguments.Any(ExposesCollectionArgument))
                || ExposesUnprotectedCollection(invocation.Instance!);
        }

        if (method.Name is SetItem or SetItems or Replace or GetRange or Slice)
        {
            return ExposesImmutableUpdate(invocation);
        }

        return ImmutableRemovingMethods.Contains(method.Name)
            ? types.ContainsMutableCollection(method.ReturnType)
                || (!RemovesOnlyAddedItem(invocation) && ExposesUnprotectedCollection(invocation.Instance!))
            : null;
    }

    private bool? ExposesBuilderResult(IInvocationOperation invocation)
    {
        var original = ReadBuilderSource(invocation, out var unknownContents);
        if (unknownContents)
        {
            return true;
        }

        return original is null ? null : types.ContainsMutableCollection(invocation.TargetMethod.ReturnType)
            || ExposesUnprotectedCollection(original);
    }

    private IOperation? ReadBuilderSource(IInvocationOperation invocation) => ReadBuilderSource(invocation, out _);

    private IOperation? ReadBuilderSource(IInvocationOperation invocation, out bool unknownContents)
    {
        unknownContents = false;
        var method = invocation.TargetMethod;
        if (method.Name is not (nameof(ImmutableArray<>.Builder.ToImmutable) or nameof(ImmutableArray<>.Builder.MoveToImmutable) or nameof(ImmutableArray<>.Builder.DrainToImmutable))
            || method.ContainingType is not { Name: nameof(ImmutableArray<>.Builder), ContainingType: { } collection }
            || !types.IsImmutableCollectionType(collection)
            || !SymbolEqualityComparer.Default.Equals(method.ReturnType, collection)
            || invocation.Instance is not { } receiver)
        {
            return null;
        }

        var (resolved, mayHaveChanged) = ResolveCopiedElementsLocal(ResolveProjectionSource(receiver));
        unknownContents = mayHaveChanged;
        return resolved is IInvocationOperation
        {
            TargetMethod.Name: nameof(ImmutableArray<>.ToBuilder),
            Instance: { } original,
            Arguments.IsEmpty: true
        } toBuilder
            && SymbolEqualityComparer.Default.Equals(toBuilder.TargetMethod.ContainingType, collection)
            && SymbolEqualityComparer.Default.Equals(toBuilder.Type, method.ContainingType)
                ? original
                : null;
    }

    private bool ExposesImmutablePeek(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (ReadIndexedElements(invocation.Instance, method.ContainingType) is { } elements)
        {
            var position = method.ContainingType.Name == nameof(ImmutableStack<>) ? elements.Count - 1 : 0;
            return elements.Count != 0 && ExposesUnprotectedCollection(elements[position]);
        }

        return HasUnprotectedType(method.ReturnType) || ExposesCopiedElements(invocation.Instance!);
    }

    private bool IsReadOnlyWrapperFactory(IMethodSymbol method)
    {
        return method.Name == nameof(List<>.AsReadOnly) && types.IsReadOnlyWrapper(method.ReturnType)
            && (types.IsListType(method.ContainingType) || method.ContainingType.SpecialType == SpecialType.System_Array);
    }

    private bool ExposesImmutableUpdate(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name is GetRange or Slice && HasEmptyLength(invocation, lengthOrdinal: 1))
        {
            return types.ContainsMutableCollection(method.ReturnType);
        }

        if (method.ContainingType.Arity == 1 && ReadIndexedElements(invocation, method.ContainingType) is { } elements)
        {
            return types.ContainsMutableCollection(method.ReturnType) || elements.Any(ExposesUnprotectedCollection);
        }

        if (method.ContainingType.Arity == 2 && ExposesKnownDictionaryEntries(invocation) is { } exposesEntries)
        {
            return types.ContainsMutableCollection(method.ReturnType) || exposesEntries;
        }

        var values = method.Name == Replace
            ? invocation.Arguments.Where(argument => argument.Parameter!.Ordinal == 1)
            : invocation.Arguments;
        return HasUnprotectedType(method.ReturnType) || values.Any(ExposesErasedArgument)
            || ExposesUnprotectedCollection(invocation.Instance!);
    }

    private List<IOperation>? ReadIndexedElements(IOperation? operation, INamedTypeSymbol collectionType)
    {
        if (operation is not null)
        {
            operation = ResolveConditionalAccess(operation);
        }

        if (IsFrameworkEmpty(operation, collectionType))
        {
            return [];
        }

        var literal = GetCollectionExpression(operation);
        if (literal is not null && SymbolEqualityComparer.Default.Equals(operation!.Type, collectionType)
            && literal.Elements.All(element => element is not ISpreadOperation))
        {
            return [.. literal.Elements];
        }

        if (operation is not IInvocationOperation invocation
            || !SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ReturnType, collectionType))
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (ReadBuilderSource(invocation) is { } original)
        {
            return ReadIndexedElements(original, collectionType);
        }

        if (types.IsImmutableElementFactory(method) || types.IsImmutableCollectionCopy(method))
        {
            return ReadIndexedFactoryElements(invocation);
        }

        if (method.Name == nameof(ImmutableList<>.Clear) && SymbolEqualityComparer.Default.Equals(method.ContainingType, collectionType))
        {
            return [];
        }

        if (!IndexedImmutableUpdates.Contains(method.Name)
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType, collectionType)
            || ReadIndexedElements(invocation.Instance, collectionType) is not { } elements)
        {
            return null;
        }

        return ApplyIndexedUpdate(invocation, elements);
    }

    private List<IOperation>? ReadIndexedFactoryElements(IInvocationOperation invocation)
    {
        if (invocation.Arguments.Length == 1
            && invocation.Arguments[0].Parameter!.OriginalDefinition.Type is { TypeKind: not TypeKind.TypeParameter } input
            && types.IsCollection(input))
        {
            return ReadListElements(invocation.Arguments[0].Value);
        }

        return invocation.Arguments.All(argument => argument.Parameter!.OriginalDefinition.Type is ITypeParameterSymbol)
            ? [.. invocation.Arguments.OrderBy(argument => argument.Parameter!.Ordinal).Select(argument => argument.Value)]
            : null;
    }

    private static List<IOperation>? ApplyIndexedUpdate(IInvocationOperation invocation, List<IOperation> elements)
    {
        var methodName = invocation.TargetMethod.Name;
        switch (methodName)
        {
            case nameof(ImmutableList<>.Add) or nameof(ImmutableStack<>.Push) or nameof(ImmutableQueue<>.Enqueue):
                elements.Add(invocation.Arguments[0].Value);
                return elements;
            case nameof(ImmutableStack<>.Pop) or nameof(ImmutableQueue<>.Dequeue) when invocation.Arguments.IsEmpty && elements.Count != 0:
                elements.RemoveAt(methodName == nameof(ImmutableStack<>.Pop) ? elements.Count - 1 : 0);
                return elements;
            case SetItem when invocation.Arguments.Length == 2
                && GetArgument(invocation, 0).ConstantValue is { HasValue: true, Value: int index }
                && index >= 0 && index < elements.Count:
                elements[index] = GetArgument(invocation, 1);
                return elements;
            case Replace when invocation.Arguments.Length == 2 && elements.Count == 1
                && RefersToSameReadOnlyField(elements[0], GetArgument(invocation, 0)):
                elements[0] = GetArgument(invocation, 1);
                return elements;
            case GetRange or Slice when invocation.Arguments.Length == 2
                && GetArgument(invocation, 0).ConstantValue is { HasValue: true, Value: int start }
                && GetArgument(invocation, 1).ConstantValue is { HasValue: true, Value: int length }
                && start >= 0 && length >= 0 && start <= elements.Count - length:
                return elements.GetRange(start, length);
            default:
                return null;
        }
    }

    private bool RemovesOnlyAddedItem(IInvocationOperation removal)
    {
        if (removal.TargetMethod.Name != Remove || removal.Arguments.Length != 1
            || removal.Instance is not IInvocationOperation
            {
                TargetMethod.Name: nameof(ImmutableList<>.Add),
                Arguments.Length: 1
            } addition
            || !types.IsImmutableCollectionType(addition.TargetMethod.ContainingType)
            || !IsFrameworkEmpty(addition.Instance, addition.TargetMethod.ContainingType))
        {
            return false;
        }

        return RefersToSameReadOnlyField(addition.Arguments[0].Value, removal.Arguments[0].Value);
    }

    private static bool IsFrameworkEmpty(IOperation? operation, INamedTypeSymbol collectionType)
    {
        var declaringType = operation switch
        {
            IFieldReferenceOperation { Field: { Name: nameof(ImmutableList<>.Empty), IsStatic: true, IsReadOnly: true } field } => field.ContainingType,
            IPropertyReferenceOperation { Property: { Name: nameof(ImmutableList<>.Empty), IsStatic: true, IsReadOnly: true } property } => property.ContainingType,
            _ => null
        };
        return SymbolEqualityComparer.Default.Equals(declaringType, collectionType);
    }

    private bool IsKnownEmpty(IOperation operation)
    {
        if (operation.Type is not INamedTypeSymbol type)
        {
            return false;
        }

        return operation is IDefaultValueOperation ? types.IsMemoryView(type)
            : operation is IFieldReferenceOperation or IPropertyReferenceOperation
                && (types.IsImmutableCollectionType(type) || types.IsMemoryView(type)) && IsFrameworkEmpty(operation, type);
    }

    private static bool RefersToSameReadOnlyField(IOperation left, IOperation right)
    {
        return GetReadOnlyField(left) is { } field && SymbolEqualityComparer.Default.Equals(field, GetReadOnlyField(right));
    }

    private static IFieldSymbol? GetReadOnlyField(IOperation operation)
    {
        while (operation is IConversionOperation { OperatorMethod: null } conversion)
        {
            operation = conversion.Operand;
        }

        return operation is IFieldReferenceOperation
        {
            Field.IsReadOnly: true,
            Instance: null or IInstanceReferenceOperation
        } reference ? reference.Field : null;
    }
}
