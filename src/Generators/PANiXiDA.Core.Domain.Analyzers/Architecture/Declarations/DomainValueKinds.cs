using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

internal readonly struct DomainValueKinds(bool identifier, bool valueObject, bool enumeration, bool domainEvent)
{
    internal bool Identifier { get; } = identifier;

    internal bool ValueObject { get; } = valueObject;

    internal bool Enumeration { get; } = enumeration;

    internal bool DomainEvent { get; } = domainEvent;

    internal bool HasRules => Identifier || ValueObject || Enumeration || DomainEvent;

    internal static DomainValueKinds Classify(INamedTypeSymbol type, ArchitectureTypes types) =>
        new(type.TypeKind is TypeKind.Class or TypeKind.Struct && types.IsIdentifier(type),
            types.IsValueObject(type), types.IsEnumeration(type), !type.IsAbstract && types.IsDomainEvent(type));
}
