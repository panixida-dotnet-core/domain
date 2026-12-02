using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Shared;

internal static class DomainDiagnostics
{
    internal const string Category = "PDomain";

    internal static readonly DiagnosticDescriptor EnumerationPartialRequired = new(
        "PDOMAIN101",
        "Enumeration generation requires partial types",
        "Type '{0}' must be partial to generate enumeration values",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The enumeration and all containing types must be partial so generated code can access their fields.");

    internal static readonly DiagnosticDescriptor StronglyTypedIdPartialRequired = new(
        "PDOMAIN301",
        "Identifier generation requires partial types",
        "Type '{0}' must be partial to generate the identifier string representation",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ValueObjectPartialRequired = new(
        "PDOMAIN201", "Value object generation requires partial types",
        "Type '{0}' must be partial to generate value object methods",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
