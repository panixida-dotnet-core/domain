using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

internal sealed class ImmutableScalars(Compilation compilation)
{
    private const string GuidMetadataName = "System.Guid";
    private const string DateTimeOffsetMetadataName = "System.DateTimeOffset";
    private const string DateOnlyMetadataName = "System.DateOnly";
    private const string TimeOnlyMetadataName = "System.TimeOnly";
    private const string TimeSpanMetadataName = "System.TimeSpan";

    private readonly HashSet<ISymbol> types = new(
        new[] { GuidMetadataName, DateTimeOffsetMetadataName, DateOnlyMetadataName, TimeOnlyMetadataName, TimeSpanMetadataName }
            .Select(compilation.GetTypeByMetadataName).OfType<ISymbol>(), SymbolEqualityComparer.Default);

    internal bool Contains(ITypeSymbol type) => types.Contains(type);
}
