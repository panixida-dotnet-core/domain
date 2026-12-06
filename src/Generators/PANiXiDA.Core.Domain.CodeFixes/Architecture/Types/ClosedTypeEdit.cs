using System.Runtime.CompilerServices;

using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture.Types;

internal static class ClosedTypeEdit
{
    private const string InternalsVisibleToMetadataName = "System.Runtime.CompilerServices." + nameof(InternalsVisibleToAttribute);

    internal static bool HasClosedAccessibility(INamedTypeSymbol type, Compilation compilation)
    {
        var isInternal = false;
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal || current.DeclaredAccessibility == Accessibility.Private)
            {
                return true;
            }

            isInternal |= current.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal;
        }

        var friendAttribute = compilation.GetTypeByMetadataName(InternalsVisibleToMetadataName);
        return isInternal && !type.ContainingAssembly.GetAttributes().Any(attribute =>
            SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, friendAttribute));
    }
}
