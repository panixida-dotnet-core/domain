using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool? ExposesCollectionSearch(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        var method = invocation.TargetMethod;
        if (method.Name is not (nameof(Array.Find) or nameof(Array.FindLast))
            || (method.ContainingType.SpecialType != SpecialType.System_Array && !types.IsListType(method.ContainingType)))
        {
            return null;
        }

        var (source, match) = invocation.Instance is { } receiver
            ? (receiver, GetArgument(invocation, 0))
            : (GetArgument(invocation, 0), GetArgument(invocation, 1));
        var predicate = ReadConstantPredicate(match);
        if (predicate == false)
        {
            return false;
        }

        if (ReadPositionalInputs(source) is not { } elements)
        {
            return ExposesFlattenedValues(source, filterType);
        }

        if (predicate == true && elements.Count > 0)
        {
            var position = method.Name == nameof(Array.Find) ? 0 : elements.Count - 1;
            return elements[position].ExposesCollection(filterType);
        }

        return elements.Any(element => element.ExposesCollection(filterType));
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
        if (name is nameof(Enumerable.ElementAt) or nameof(Enumerable.ElementAtOrDefault))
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

        if (name is nameof(Enumerable.Single) or nameof(Enumerable.SingleOrDefault) && elements.Count != 1)
        {
            return [];
        }

        var position = name is nameof(Enumerable.Last) or nameof(Enumerable.LastOrDefault) ? elements.Count - 1 : 0;
        return [elements[position]];
    }

    private bool ExposesOptionalCollection(IOperation? operation)
    {
        return operation is not null && ExposesUnprotectedCollection(operation);
    }
}
