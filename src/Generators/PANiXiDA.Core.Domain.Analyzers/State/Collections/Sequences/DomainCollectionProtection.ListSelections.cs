using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool IsListSelection(IMethodSymbol method) =>
        method.Name is nameof(List<>.FindAll) or nameof(List<>.GetRange) && types.IsListType(method.ContainingType);

    private bool ExposesListSelection(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        return ReadListSelectionInputs(invocation, requireExact: false) is { } retained
            ? retained.Any(input => input.ExposesCollection(filterType))
            : ExposesFlattenedValues(invocation.Instance!, filterType);
    }

    private List<ProjectionInput>? ReadListSelectionInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = invocation.Instance!;
        if (invocation.TargetMethod.Name == nameof(List<>.FindAll))
        {
            return ReadWhereInputs(source, GetArgument(invocation, 0), requireExact);
        }

        if (HasEmptyLength(invocation, lengthOrdinal: 1))
        {
            return [];
        }

        var exact = ReadSequenceInputs(source, requireExact: true);
        return ReadCollectionRange(exact, invocation.Arguments, offsetOrdinal: 0)
            ?? (requireExact ? null : exact ?? ReadSequenceInputs(source, requireExact: false));
    }
}
