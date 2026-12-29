using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal static class AbstractionKindAnalysis
{
    private const string KindMessage = "Type '{0}' must be an interface, abstract class, static class, or delegate in Abstractions";

    internal static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (IsAllowed(type) || !HasAbstractionsNamespace(type))
        {
            return;
        }

        var location = SourceDeclarations.GetAuthoredLocation(context, type) ?? type.Locations[0];
        context.ReportDiagnostic(CreateDiagnostic(type, location));
    }

    internal static bool IsAllowed(INamedTypeSymbol type) =>
        type is { TypeKind: TypeKind.Interface or TypeKind.Delegate }
            or { TypeKind: TypeKind.Class, IsAbstract: true }
            or { TypeKind: TypeKind.Class, IsStatic: true };

    internal static Diagnostic CreateDiagnostic(INamedTypeSymbol type, Location location) =>
        Diagnostic.Create(DomainTypeLocationRules.Abstraction, location, string.Format(CultureInfo.InvariantCulture, KindMessage, type));

    private static bool HasAbstractionsNamespace(INamedTypeSymbol type)
    {
        for (var scope = type.ContainingNamespace; scope is not null; scope = scope.ContainingNamespace)
        {
            if (scope.Name == ProjectTypeLayout.AbstractionsSegment)
            {
                return true;
            }
        }

        return false;
    }
}
