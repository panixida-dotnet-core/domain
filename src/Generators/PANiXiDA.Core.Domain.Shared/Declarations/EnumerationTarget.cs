using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.Shared.Declarations;

internal static class EnumerationTarget
{
    internal static INamedTypeSymbol? Find(ClassDeclarationSyntax declaration, SemanticModel model, CancellationToken cancellationToken)
    {
        var type = model.GetDeclaredSymbol(declaration, cancellationToken)!;
        var enumerationType = model.Compilation.GetTypeByMetadataName(TypeMetadataNames.Enumeration);
        return enumerationType is not null && IsEnumeration(type, enumerationType)
            && TypeDeclarationValidator.IsFirstDeclarationWithBaseList(type, declaration, cancellationToken) ? type : null;
    }

    private static bool IsEnumeration(
        INamedTypeSymbol type,
        INamedTypeSymbol enumerationType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, enumerationType))
            {
                return SymbolEqualityComparer.Default.Equals(current.TypeArguments[0], type);
            }
        }

        return false;
    }
}
