using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private List<IOperation>? ReadOrderedElements(IInvocationOperation invocation)
    {
        var name = invocation.TargetMethod.Name;
        if (name is nameof(Enumerable.Distinct) or CollectionMethodNames.DistinctBy)
        {
            return ReadDistinctElements(invocation);
        }

        if (name is not (nameof(Enumerable.AsEnumerable) or nameof(Enumerable.Cast) or Reverse))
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
        return invocation.TargetMethod.Name == CollectionMethodNames.DistinctBy && UsesDefaultDistinctComparer(invocation)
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
        if (invocation.TargetMethod.Name != CollectionMethodNames.DistinctBy)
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
            && wrapper.TargetMethod.Name is nameof(Enumerable.AsEnumerable) or nameof(Enumerable.Cast) or Reverse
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
}
