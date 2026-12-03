namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const string TupleRest = nameof(ValueTuple<,,,,,,,>.Rest);
    private const int TupleRestOrdinal = 7;
    private const string TuplePathSeparator = ".";
}
