using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal static class DomainTypeLocationRules
{
    internal static readonly DiagnosticDescriptor Entity = new(
        DomainDiagnosticIds.EntityLocation, "Entities must follow their owner's layout", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ValueObject = new(
        DomainDiagnosticIds.ValueObjectLocation, "Value objects must be located under their owner", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor Enumeration = new(
        DomainDiagnosticIds.EnumerationLocation, "Enumerations must be located under their owner or in Common", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DomainEvent = new(
        DomainDiagnosticIds.DomainEventLocation, "Domain events must be located in an Events folder and namespace", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);
}
