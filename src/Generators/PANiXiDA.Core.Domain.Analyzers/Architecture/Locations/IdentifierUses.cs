using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal static class IdentifierUses
{
    internal static HashSet<ITypeSymbol> GetTypes(IEnumerable<INamedTypeSymbol> owners, CancellationToken cancellationToken)
    {
        var used = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var owner in owners)
        {
            for (var level = owner; level is not null; level = level.BaseType)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var includeStatic = SymbolEqualityComparer.Default.Equals(level, owner);
                foreach (var member in level.GetMembers().Where(member => IsVisible(member, includeStatic)))
                {
                    AddMemberTypes(member, used);
                }
            }
        }

        return used;
    }

    private static bool IsVisible(ISymbol member, bool includeStatic) =>
        member.DeclaredAccessibility == Accessibility.Public && (includeStatic || !member.IsStatic);

    private static void AddMemberTypes(ISymbol member, HashSet<ITypeSymbol> used)
    {
        switch (member)
        {
            case IPropertySymbol { RefKind: RefKind.None } property:
                used.Add(ArchitectureTypes.UnwrapNullable(property.Type));
                break;
            case IMethodSymbol { MethodKind: not (MethodKind.Constructor or MethodKind.StaticConstructor) } method:
                foreach (var parameter in method.Parameters.Where(parameter => parameter.RefKind == RefKind.None))
                {
                    used.Add(parameter.Type);
                }
                break;
        }
    }
}
