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

    internal static readonly DiagnosticDescriptor RepositoryLocation = new(
        DomainDiagnosticIds.RepositoryLocation, "Repositories must be located in Domain abstractions", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor RepositoryName = new(
        DomainDiagnosticIds.RepositoryName, "Repositories must match the plural name of the aggregate root",
        "Repository '{0}' must be named '{1}' and reside under feature '{2}'",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor AggregateRoot = new(
        DomainDiagnosticIds.AggregateRootLocation, "Aggregate roots must be located in their plural folder and namespace", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor Identifier = new(
        DomainDiagnosticIds.IdentifierLocation, "Strongly typed IDs must match their owner and its layout", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor Abstraction = new(
        DomainDiagnosticIds.AbstractionLocation, "Domain abstractions must match their namespace and source file", "{0}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);
}
