using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal static class EventPayloadAnalysis
{
    private const string BackingFieldPrefix = "<";
    private const string BackingFieldSuffix = ">k__BackingField";
    private const string ByReferenceType = "by-reference {0}";

    internal static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol type, Location root, ImmutableScalars scalars)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            CheckMembers(context, type, current, root, scalars);
        }
    }

    private static void CheckMembers(SymbolAnalysisContext context, INamedTypeSymbol type, INamedTypeSymbol ownerType,
        Location root, ImmutableScalars scalars)
    {
        var reported = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var member in ownerType.GetMembers().Where(member => !member.IsStatic))
        {
            if (DescribeInvalidPayload(member, scalars) is not { } description)
            {
                continue;
            }

            var owner = member is IFieldSymbol fieldMember ? PayloadOwner(fieldMember) : member;
            if (reported.Add(owner))
            {
                var location = SymbolEqualityComparer.Default.Equals(ownerType, type)
                    ? SourceDeclarations.GetAuthoredLocation(context, owner) ?? root
                    : root;
                context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.ScalarDomainEventPayload,
                    location, type, owner, description));
            }
        }
    }

    private static string? DescribeInvalidPayload(ISymbol member, ImmutableScalars scalars)
    {
        var payloadType = member switch
        {
            IPropertySymbol { DeclaredAccessibility: Accessibility.Public } property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null
        };
        if (payloadType is null || payloadType.TypeKind == TypeKind.Error)
        {
            return null;
        }

        if (member is IPropertySymbol { RefKind: not RefKind.None })
        {
            return string.Format(CultureInfo.InvariantCulture, ByReferenceType, payloadType);
        }

        return scalars.Contains(ArchitectureTypes.UnwrapNullable(payloadType)) ? null : payloadType.ToDisplayString();
    }

    private static ISymbol PayloadOwner(IFieldSymbol field)
    {
        if (field.AssociatedSymbol is { } owner)
        {
            return owner;
        }

        if (field.Locations.Any(location => location.IsInSource)
            || !field.MetadataName.StartsWith(BackingFieldPrefix, StringComparison.Ordinal)
            || !field.MetadataName.EndsWith(BackingFieldSuffix, StringComparison.Ordinal))
        {
            return field;
        }

        var propertyName = field.MetadataName.Substring(BackingFieldPrefix.Length,
            field.MetadataName.Length - BackingFieldPrefix.Length - BackingFieldSuffix.Length);
        return (ISymbol?)field.ContainingType.GetMembers(propertyName).OfType<IPropertySymbol>().FirstOrDefault(property =>
            property.IsStatic == field.IsStatic && SymbolEqualityComparer.Default.Equals(property.Type, field.Type)) ?? field;
    }
}
