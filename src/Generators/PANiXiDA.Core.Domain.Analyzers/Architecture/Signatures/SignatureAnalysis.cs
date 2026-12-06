using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

internal static class SignatureAnalysis
{
    internal static void AnalyzeEntityMethods(SymbolAnalysisContext context, INamedTypeSymbol type, ArchitectureTypes types)
    {
        foreach (var method in type.GetMembers().OfType<IMethodSymbol>()
            .Where(method => method.MethodKind == MethodKind.Ordinary && method.DeclaredAccessibility != Accessibility.Private))
        {
            foreach (var parameter in method.Parameters)
            {
                var location = DeclarationAnalysis.GetAuthorLocation(parameter);
                if (location is not null && !IsAllowedEntityParameter(parameter, types))
                {
                    context.ReportDiagnostic(Diagnostic.Create(ArchitectureRules.EntityParameter, location,
                        parameter.Name, parameter.Type));
                }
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
