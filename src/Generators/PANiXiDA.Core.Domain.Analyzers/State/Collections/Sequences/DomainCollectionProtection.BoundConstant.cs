using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private readonly struct BoundConstant(object? value, ITypeSymbol? type)
    {
        public object? Value { get; } = value;

        public ITypeSymbol? Type { get; } = type;
    }
}
