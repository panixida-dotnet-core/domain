using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool? ExposesArrayInvocation(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        var method = invocation.TargetMethod;
        if (IsArrayGetValue(method))
        {
            return ExposesArrayGetValue(invocation, filterType);
        }

        return IsArrayClone(method)
            ? filterType is null || ReadTypeFilterMatch(invocation.Instance!, filterType) != false
            : null;
    }

    private static bool IsArrayGetValue(IMethodSymbol method) =>
        method.ContainingType.SpecialType == SpecialType.System_Array && method.Name == nameof(Array.GetValue);

    private static bool IsArrayClone(IMethodSymbol method) =>
        method.ContainingType.SpecialType == SpecialType.System_Array && method.Name == nameof(Array.Clone);

    private bool ExposesArrayGetValue(IInvocationOperation invocation, ITypeSymbol? filterType)
    {
        var receiver = invocation.Instance!;
        var indices = ReadArrayGetValueIndices(invocation);
        if (indices.IsDefault)
        {
            return ExposesReturnedSequence(UnwrapPreservingConversions(receiver), filterType);
        }

        return !indices.IsEmpty && ExposesArrayElement(invocation, receiver, indices, filterType);
    }

    private ImmutableArray<IOperation> ReadArrayGetValueIndices(IInvocationOperation invocation)
    {
        if (!invocation.TargetMethod.Parameters[0].IsParams)
        {
            return [.. invocation.Arguments.OrderBy(argument => argument.Parameter!.Ordinal).Select(argument => argument.Value)];
        }

        return ResolveProjectionValue(GetArgument(invocation, 0)) switch
        {
            IArrayCreationOperation { Initializer: { } initializer } => initializer.ElementValues,
            ICollectionExpressionOperation literal when literal.Elements.All(element => element is not ISpreadOperation) => literal.Elements,
            IInvocationOperation empty when types.IsEmptySequenceFactory(empty.TargetMethod) => [],
            _ => default
        };
    }
}
