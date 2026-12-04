using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool IsListFindAll(IMethodSymbol method) =>
        method.Name == nameof(List<>.FindAll) && types.IsListType(method.ContainingType);

    private bool ExposesListFindAll(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        var source = invocation.Instance!;
        return ReadWhereInputs(source, GetArgument(invocation, 0), requireExact: false) is { } retained
            ? retained.Any(input => input.ExposesCollection(filterType))
            : ExposesFlattenedValues(source, filterType);
    }
}
