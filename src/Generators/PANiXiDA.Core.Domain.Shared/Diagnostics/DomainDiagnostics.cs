using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Shared.Diagnostics;

internal static class DomainDiagnostics
{
    internal const string Category = "PDomain";

    private const string EnumerationPartialRequiredTitle = "Enumeration generation requires partial types";
    private const string EnumerationPartialRequiredMessage = "Type '{0}' must be partial to generate enumeration values";
    private const string EnumerationPartialRequiredDescription = "The enumeration and all containing types must be partial so generated code can access their fields.";
    private const string StronglyTypedIdPartialRequiredTitle = "Identifier generation requires partial types";
    private const string StronglyTypedIdPartialRequiredMessage = "Type '{0}' must be partial to generate the identifier string representation";
    private const string ValueObjectPartialRequiredTitle = "Value object generation requires partial types";
    private const string ValueObjectPartialRequiredMessage = "Type '{0}' must be partial to generate value object methods";

    internal static readonly DiagnosticDescriptor EnumerationPartialRequired = new(
        DomainDiagnosticIds.EnumerationPartialRequired,
        EnumerationPartialRequiredTitle,
        EnumerationPartialRequiredMessage,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: EnumerationPartialRequiredDescription);

    internal static readonly DiagnosticDescriptor StronglyTypedIdPartialRequired = new(
        DomainDiagnosticIds.StronglyTypedIdPartialRequired,
        StronglyTypedIdPartialRequiredTitle,
        StronglyTypedIdPartialRequiredMessage,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ValueObjectPartialRequired = new(
        DomainDiagnosticIds.ValueObjectPartialRequired, ValueObjectPartialRequiredTitle,
        ValueObjectPartialRequiredMessage,
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);
}
