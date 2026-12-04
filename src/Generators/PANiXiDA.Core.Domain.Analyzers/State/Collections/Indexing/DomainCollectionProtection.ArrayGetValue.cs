using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static bool IsArrayGetValue(IMethodSymbol method) =>
        method.ContainingType.SpecialType == SpecialType.System_Array && method.Name == nameof(Array.GetValue);

    private bool ExposesArrayGetValue(IInvocationOperation invocation, ITypeSymbol? filterType = null)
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
