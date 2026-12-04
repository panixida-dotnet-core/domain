using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Types;

internal sealed partial class DomainStateTypes
{
    private const string KeyValuePairCreateMethodName = "Create";

    private static readonly HashSet<string> EnumerableScalarQueries = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.All), nameof(Enumerable.Any), nameof(Enumerable.Contains), nameof(Enumerable.Count),
        nameof(Enumerable.LongCount), nameof(Enumerable.SequenceEqual)
    };

    internal bool UsesTypedValueEquality(ITypeSymbol type)
    {
        return type.SpecialType == SpecialType.None && !IsImmutableCollectionType(type) && !IsMemoryView(type)
            && type.AllInterfaces.Any(candidate => Matches(candidate, equatableType)
                && SymbolEqualityComparer.Default.Equals(candidate.TypeArguments[0], type));
    }

    internal bool IsCollection(ITypeSymbol type)
    {
        return type.SpecialType != SpecialType.System_String
            && (type is IArrayTypeSymbol || IsMemoryView(type) || Implements(type, enumerable) || Implements(type, asyncEnumerable));
    }

    internal bool ContainsCollection(ITypeSymbol type)
    {
        return IsCollection(type) || GetTypeArguments(type).Any(ContainsCollection);
    }

    internal bool ContainsMutableCollection(ITypeSymbol type)
    {
        return ContainsUnprotectedCollection(type, allowReadOnlyInterfaces: true);
    }

    internal bool ContainsUnprotectedCollection(ITypeSymbol type)
    {
        return ContainsUnprotectedCollection(type, allowReadOnlyInterfaces: false);
    }

    internal bool IsReadOnlyView(ITypeSymbol type)
    {
        return readOnlyViews.Contains(type.OriginalDefinition);
    }

    internal bool IsMemoryView(ITypeSymbol type)
    {
        return IsReadOnlyView(type) || mutableViews.Contains(type.OriginalDefinition);
    }

    internal bool HasErasedType(ITypeSymbol type)
    {
        return type.SpecialType == SpecialType.System_Object
            || type.TypeKind is TypeKind.Dynamic or TypeKind.Interface
            || GetTypeArguments(type).Any(HasErasedType);
    }

    internal bool IsTaskType(INamedTypeSymbol type)
    {
        return taskTypes.Contains(type.OriginalDefinition);
    }

    internal bool IsTaskResultFactory(IMethodSymbol method)
    {
        return method.Name == nameof(Task.FromResult) && taskFactoryTypes.Contains(method.ContainingType);
    }

    internal bool IsValueTaskResultConstructor(IMethodSymbol constructor)
    {
        return valueTaskType is not null
            && SymbolEqualityComparer.Default.Equals(valueTaskType, constructor.ContainingType.OriginalDefinition)
            && constructor.Parameters.Length == 1
            && SymbolEqualityComparer.Default.Equals(constructor.OriginalDefinition.Parameters[0].Type, valueTaskType.TypeParameters[0]);
    }

    internal bool IsValueTaskWrappingParameter(IParameterSymbol parameter)
    {
        return Matches(parameter.ContainingType!, valueTaskType)
            && taskTypes.Contains(parameter.OriginalDefinition.Type.OriginalDefinition);
    }

    internal bool IsImmutableCollectionType(ITypeSymbol type)
    {
        return immutableCollections.Contains(type.OriginalDefinition);
    }

    internal bool IsDefaultComparer(IPropertySymbol property)
    {
        return property is { Name: nameof(Comparer<>.Default), IsStatic: true } && comparerTypes.Contains(property.ContainingType.OriginalDefinition);
    }

    internal bool IsOrdinalIgnoreCaseComparer(IPropertySymbol property)
    {
        return property.Name == nameof(StringComparer.OrdinalIgnoreCase)
            && SymbolEqualityComparer.Default.Equals(property.ContainingType, stringComparerType);
    }

    internal bool IsReferenceTuple(ITypeSymbol type)
    {
        return referenceTupleTypes.Contains(type.OriginalDefinition);
    }

    internal bool IsReferenceTupleFactory(IMethodSymbol method)
    {
        return method.Name == nameof(Tuple.Create) && SymbolEqualityComparer.Default.Equals(method.ContainingType, tupleFactory)
            && IsReferenceTuple(method.ReturnType);
    }

    internal bool IsImmutableElementFactory(IMethodSymbol method)
    {
        return method.Name is nameof(ImmutableArray.Create) or nameof(ImmutableArray.CreateRange)
            && immutableFactories.Contains(method.ContainingType)
            && method.ReturnType is INamedTypeSymbol result
            && method.Arity == result.Arity
            && IsImmutableCollectionType(result);
    }

    internal bool IsImmutableCollectionCopy(IMethodSymbol method)
    {
        return ImmutableCopyMethods.Contains(method.Name)
            && protectedCopyFactories.Contains(method.ContainingType)
            && IsProtectedCollectionType(method.ReturnType)
            && method.Parameters.All(parameter => parameter.Type.TypeKind != TypeKind.Delegate);
    }

    internal bool IsDictionaryProjection(IMethodSymbol method)
    {
        return method.Name is nameof(ImmutableDictionary.ToImmutableDictionary) or nameof(ImmutableSortedDictionary.ToImmutableSortedDictionary) or CollectionMethodNames.ToFrozenDictionary
            && protectedCopyFactories.Contains(method.ContainingType)
            && method.Parameters.Any(parameter => parameter.Type.TypeKind == TypeKind.Delegate);
    }

    internal bool IsKeyValuePair(ITypeSymbol type)
    {
        return Matches(type, keyValuePair);
    }

    internal bool IsKeyValuePairFactory(IMethodSymbol method)
    {
        return method.Name == KeyValuePairCreateMethodName && SymbolEqualityComparer.Default.Equals(method.ContainingType, keyValuePairFactory)
            && IsKeyValuePair(method.ReturnType);
    }

    internal bool RetainsConstructorElements(ITypeSymbol type)
    {
        return IsMemoryView(type) || IsReadOnlyWrapper(type) || elementRetainingCollections.Contains(type.OriginalDefinition);
    }

    internal bool IsEnumerableCopy(IMethodSymbol method)
    {
        return method.Name is nameof(Enumerable.ToArray) or nameof(Enumerable.ToList)
            && (Matches(method.ContainingType, enumerableMethods) || Matches(method.ContainingType, immutableArrayMethods));
    }

    internal bool IsEnumerableElementOperator(IMethodSymbol method)
    {
        return EnumerableElementMethods.Contains(method.Name)
            && (Matches(method.ContainingType, enumerableMethods) || Matches(method.ContainingType, immutableArrayMethods));
    }

    internal bool IsEnumerableElementAddition(IMethodSymbol method)
    {
        return EnumerableElementAdditionMethods.Contains(method.Name)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableRepeat(IMethodSymbol method)
    {
        return method.Name == nameof(Enumerable.Repeat) && Matches(method.ContainingType, enumerableMethods);
    }

    internal bool IsEmptySequenceFactory(IMethodSymbol method)
    {
        return method.Name == nameof(Enumerable.Empty) && (method.ContainingType.SpecialType == SpecialType.System_Array
            || Matches(method.ContainingType, enumerableMethods));
    }

    internal bool IsSequenceProjection(IMethodSymbol method)
    {
        return method.Name switch
        {
            nameof(List<>.ConvertAll) => method.ContainingType.SpecialType == SpecialType.System_Array || IsListType(method.ContainingType),
            nameof(Enumerable.Select) or nameof(Enumerable.SelectMany) =>
                Matches(method.ContainingType, enumerableMethods) || Matches(method.ContainingType, immutableArrayMethods),
            _ => false
        };
    }

    internal bool IsEnumerableWhere(IMethodSymbol method)
    {
        return method.Name == nameof(Enumerable.Where) && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableScalarQuery(IMethodSymbol method)
    {
        return EnumerableScalarQueries.Contains(method.Name) && Matches(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableElementPreserving(IMethodSymbol method)
    {
        return EnumerableElementPreservingMethods.Contains(method.Name)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsEnumerableSelection(IMethodSymbol method)
    {
        return EnumerableSelectionMethods.Contains(method.Name)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, enumerableMethods);
    }

    internal bool IsMemoryProjection(IMethodSymbol method)
    {
        return method.Name is nameof(MemoryExtensions.AsMemory) or nameof(MemoryExtensions.AsSpan) && Matches(method.ContainingType, memoryExtensions);
    }

    internal bool IsListType(INamedTypeSymbol type)
    {
        return Matches(type, listType);
    }

    internal bool HasIndexedConstructor(ITypeSymbol type)
    {
        return indexedConstructorTypes.Contains(type.OriginalDefinition);
    }

    internal bool IsReadOnlyCollectionInterface(INamedTypeSymbol type)
    {
        return readOnlyInterfaces.Contains(type.OriginalDefinition);
    }

    internal bool IsProtectedCollectionType(ITypeSymbol type)
    {
        return IsReadOnlyView(type) || IsReadOnlyWrapper(type) || IsStandardImmutableCollection(type);
    }

    internal bool IsStandardImmutableCollection(ITypeSymbol type) => protectedCollections.Contains(type.OriginalDefinition);

    internal bool IsReadOnlyWrapper(ITypeSymbol type)
    {
        return readOnlyWrappers.Contains(type.OriginalDefinition);
    }

    internal static IEnumerable<ITypeSymbol> GetTypeArguments(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            yield return array.ElementType;
        }

        for (var namedType = type as INamedTypeSymbol; namedType is not null; namedType = namedType.ContainingType)
        {
            foreach (var argument in namedType.TypeArguments)
            {
                yield return argument;
            }
        }
    }

    internal IEnumerable<ITypeSymbol> GetCollectionElements(ITypeSymbol? type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return [array.ElementType];
        }

        if (type is INamedTypeSymbol view && IsMemoryView(view))
        {
            return view.TypeArguments;
        }

        IEnumerable<INamedTypeSymbol> interfaces = type switch
        {
            INamedTypeSymbol named => named.AllInterfaces.Add(named),
            ITypeParameterSymbol parameter => parameter.AllInterfaces.Concat(parameter.ConstraintTypes.OfType<INamedTypeSymbol>()),
            _ => []
        };
        return interfaces
            .Where(item => Matches(item, genericEnumerable) || Matches(item, asyncEnumerable))
            .Select(item => item.TypeArguments[0])
            .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default);
    }

    private bool ContainsUnprotectedCollection(ITypeSymbol type, bool allowReadOnlyInterfaces)
    {
        if (IsCollection(type)
            && !IsProtectedCollectionType(type)
            && !(allowReadOnlyInterfaces && readOnlyInterfaces.Contains(type.OriginalDefinition)))
        {
            return true;
        }

        return GetTypeArguments(type).Any(item => ContainsUnprotectedCollection(item, allowReadOnlyInterfaces));
    }
}
