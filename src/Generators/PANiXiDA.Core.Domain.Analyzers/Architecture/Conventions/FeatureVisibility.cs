using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal static class FeatureVisibility
{
    internal static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, ArchitectureTypes types)
    {
        if (type.TypeKind == TypeKind.Class && !IsPublic(type) && IsFeatureNamespace(type.ContainingNamespace)
            && !type.GetAttributes().Any(types.IsCompilerGeneratedAttribute))
        {
            context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.FeatureVisibility, location, type));
        }
    }

    private static bool IsFeatureNamespace(INamespaceSymbol scope)
    {
        for (var current = scope; !current.IsGlobalNamespace; current = current.ContainingNamespace)
        {
            if (current.Name is ProjectTypeLayout.ValueObjectsSegment or ProjectTypeLayout.PoliciesSegment or ProjectTypeLayout.SpecificationsSegment)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsPublic(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility != Accessibility.Public || current.IsFileLocal)
            {
                return false;
            }
        }

        return true;
    }
}
