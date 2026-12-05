using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

internal static class ArchitectureRules
{
    internal static readonly DiagnosticDescriptor ImmutableValueObject = new(
        DomainDiagnosticIds.ImmutableValueObject,
        "Value object state must be immutable",
        "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ImmutableEnumeration = new(
        DomainDiagnosticIds.ImmutableEnumeration,
        "Enumeration state must be immutable",
        "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ImmutableDomainEvent = new(
        DomainDiagnosticIds.ImmutableDomainEvent,
        "Domain event state must be immutable",
        "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ImmutableIdentifier = new(
        DomainDiagnosticIds.ImmutableIdentifier,
        "Strongly typed ID state must be immutable",
        "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor RepositorySignature = new(
        DomainDiagnosticIds.RepositorySignature,
        "Repository signatures must use domain types",
        "Repository method '{0}' uses unsupported type '{1}' in its {2}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor EntityParameter = new(
        DomainDiagnosticIds.EntityParameter,
        "Entity and aggregate methods must accept domain types",
        "Method parameter '{0}' must use a domain type, found '{1}'",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DomainValueProperty = new(
        DomainDiagnosticIds.DomainValueProperty,
        "Value object and enumeration properties must be get-only",
        "Property '{0}' must have a public getter and no setter or init accessor",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor IdentifierConstructor = new(
        DomainDiagnosticIds.IdentifierConstructor,
        "Strongly typed ID constructors must be private",
        "Strongly typed ID '{0}' must declare only private instance constructors",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor IdentifierProperty = new(
        DomainDiagnosticIds.IdentifierProperty,
        "Strongly typed ID properties must be get-only",
        "Property '{0}' must have a public getter and no setter or init accessor",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DefaultIdentifier = new(
        DomainDiagnosticIds.DefaultIdentifier,
        "Do not create default strongly typed IDs",
        "Use a factory or an explicit valid fallback for strongly typed ID '{0}'",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ReflectiveIdentifierCreation = new(
        DomainDiagnosticIds.ReflectiveIdentifierCreation,
        "Strongly typed IDs must use their factories",
        "Create strongly typed ID '{0}' through its factory instead of passing constructor arguments to Activator.CreateInstance",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);
}
