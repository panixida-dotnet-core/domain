using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

internal static class ValueDeclarationAnalysis
{
    internal static void CheckValueProperties(SymbolAnalysisContext context, INamedTypeSymbol type, Location root)
    {
        var properties = new List<IPropertySymbol>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (!SymbolEqualityComparer.Default.Equals(current, type)
                    && (property.IsStatic || property.DeclaredAccessibility == Accessibility.Private))
                {
                    continue;
                }

                if (!properties.Any(derived => HidesProperty(derived, property)))
                {
                    CheckProperty(context, property, root, ArchitectureRules.DomainValueProperty);
                }

                properties.Add(property);
            }
        }
    }

    internal static void CheckIdentifier(SymbolAnalysisContext context, INamedTypeSymbol type, Location root)
    {
        foreach (var constructor in type.InstanceConstructors)
        {
            if (constructor.DeclaredAccessibility != Accessibility.Private
                && !(type.IsValueType && constructor.IsImplicitlyDeclared && constructor.Parameters.IsEmpty))
            {
                context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.IdentifierConstructor,
                    DeclarationAnalysis.LocationFor(constructor, root), type.Name));
            }
        }

        foreach (var property in type.GetMembers().OfType<IPropertySymbol>().Where(property => !property.IsStatic && !property.IsImplicitlyDeclared))
        {
            CheckProperty(context, property, root, ArchitectureRules.IdentifierProperty);
        }
    }

    private static void CheckProperty(SymbolAnalysisContext context, IPropertySymbol property,
        Location root, DiagnosticDescriptor rule)
    {
        if (property.GetMethod?.DeclaredAccessibility != Accessibility.Public || property.SetMethod is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(rule, DeclarationAnalysis.LocationFor(property, root), property));
        }
    }

    private static bool HidesProperty(IPropertySymbol derived, IPropertySymbol inherited)
    {
        for (var overridden = derived.OverriddenProperty; overridden is not null; overridden = overridden.OverriddenProperty)
        {
            if (SymbolEqualityComparer.Default.Equals(overridden, inherited))
            {
                return true;
            }
        }

        return derived.MetadataName == inherited.MetadataName && derived.IsStatic == inherited.IsStatic
            && SymbolEqualityComparer.Default.Equals(derived.Type, inherited.Type)
            && derived.Parameters.Select(parameter => parameter.Type)
                .SequenceEqual(inherited.Parameters.Select(parameter => parameter.Type), SymbolEqualityComparer.Default);
    }
}
