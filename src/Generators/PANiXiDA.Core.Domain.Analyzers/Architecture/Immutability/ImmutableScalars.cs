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

    internal bool Contains(ITypeSymbol type) =>
        type.TypeKind == TypeKind.Enum
        || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char
            or SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16
            or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr or SpecialType.System_Single or SpecialType.System_Double
            or SpecialType.System_Decimal or SpecialType.System_String or SpecialType.System_DateTime
        || types.Contains(type);
}
