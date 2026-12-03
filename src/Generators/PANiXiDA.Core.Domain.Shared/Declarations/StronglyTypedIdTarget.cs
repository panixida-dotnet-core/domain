using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.Shared.Declarations;

internal static class StronglyTypedIdTarget
{
    private const string IdentifierMetadataName = "PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId";

    internal static (INamedTypeSymbol Type, INamedTypeSymbol Interface)? Find(TypeDeclarationSyntax declaration, SemanticModel model,
        CancellationToken cancellationToken)
    {
        var type = model.GetDeclaredSymbol(declaration, cancellationToken)!;
        var identifierType = model.Compilation.GetTypeByMetadataName(IdentifierMetadataName);
        if (type.TypeKind != TypeKind.Struct || identifierType is null
            || !type.AllInterfaces.Any(item => SymbolEqualityComparer.Default.Equals(item, identifierType))
            || HasDeclaredToString(type))
        {
            return null;
        }

        return TypeDeclarationValidator.IsFirstDeclarationWithBaseList(type, declaration, cancellationToken) ? (type, identifierType) : null;
    }

    private static bool HasDeclaredToString(INamedTypeSymbol type)
    {
        return type.GetMembers(nameof(object.ToString)).OfType<IMethodSymbol>().Any(method =>
            !method.IsImplicitlyDeclared && method.MethodKind == MethodKind.Ordinary
            && method.Arity == 0 && method.Parameters.IsEmpty);
    }
}
