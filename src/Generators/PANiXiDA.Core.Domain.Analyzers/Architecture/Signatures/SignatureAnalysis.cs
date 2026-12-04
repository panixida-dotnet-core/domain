using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

internal static class SignatureAnalysis
{
    private const string ReturnType = "return type";
    private const string Parameter = "parameter";

    internal static void AnalyzeEntityMethods(SymbolAnalysisContext context, INamedTypeSymbol type, ArchitectureTypes types)
    {
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>()
            .Where(method => method.MethodKind == MethodKind.Ordinary && method.DeclaredAccessibility != Accessibility.Private))
        {
            foreach (var parameter in method.Parameters)
            {
                var location = parameter.Locations.FirstOrDefault(DomainArchitectureAnalyzer.IsAuthorSource);
                if (location is not null && !IsAllowedEntityParameter(parameter, types))
                {
                    context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.EntityParameter, location,
                        parameter.Name, parameter.Type));
                }
            }
        }
    }

    internal static void AnalyzeRepositoryMethods(SymbolAnalysisContext context, INamedTypeSymbol type, ArchitectureTypes types)
    {
        var contracts = new RepositorySignatureTypes(context.Compilation, types);
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>()
            .Where(method => !method.IsStatic && method.DeclaredAccessibility == Accessibility.Public))
        {
            var location = (method.AssociatedSymbol ?? method).Locations.FirstOrDefault(DomainArchitectureAnalyzer.IsAuthorSource);
            if (location is null)
            {
                continue;
            }

            if (!contracts.IsAllowed(method.ReturnType))
            {
                context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.RepositorySignature, location,
                    method, method.ReturnType, ReturnType));
            }

            foreach (var parameter in method.Parameters.Where(parameter => !contracts.IsAllowed(parameter.Type)))
            {
                context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.RepositorySignature,
                    DeclarationAnalysis.LocationFor(parameter, location), method, parameter.Type, Parameter));
            }
        }
    }

    private static bool IsAllowedEntityParameter(IParameterSymbol parameter, ArchitectureTypes types)
    {
        var type = ArchitectureTypes.UnwrapNullable(parameter.Type);
        if (type.TypeKind == TypeKind.Error)
        {
            return true;
        }

        if (parameter.RefKind != RefKind.None)
        {
            return false;
        }

        if (parameter.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || !types.IsSynchronousCollection(type) || type.SpecialType == SpecialType.System_String)
        {
            return IsDomainType(type, types);
        }

        var elements = types.GetCollectionElements(type, includeAsync: false).ToArray();
        return elements.Length > 0 && elements.All(element => IsDomainType(element, types));
    }

    private static bool IsDomainType(ITypeSymbol type, ArchitectureTypes types) =>
        type.TypeKind == TypeKind.Error || types.IsDomainValue(type) || types.IsEntity(type);
}
