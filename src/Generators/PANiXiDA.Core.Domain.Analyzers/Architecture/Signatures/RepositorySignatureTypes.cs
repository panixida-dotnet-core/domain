using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

internal sealed class RepositorySignatureTypes(Compilation compilation, ArchitectureTypes types)
{
    private const string CancellationTokenMetadataName = "System.Threading.CancellationToken";

    private readonly INamedTypeSymbol? genericTask = compilation.GetTypeByMetadataName(TypeMetadataNames.GenericTask);
    private readonly INamedTypeSymbol? genericValueTask = compilation.GetTypeByMetadataName(TypeMetadataNames.GenericValueTask);
    private readonly HashSet<ISymbol> technicalTypes = new(
        new[] { TypeMetadataNames.Task, TypeMetadataNames.ValueTask, CancellationTokenMetadataName }
            .Select(compilation.GetTypeByMetadataName).OfType<ISymbol>(), SymbolEqualityComparer.Default);

    internal bool IsAllowed(ITypeSymbol type) =>
        IsAllowed(type, new ConstructedTypePath(), new HashSet<ISymbol>(SymbolEqualityComparer.Default));

    private bool IsAllowed(ITypeSymbol type, ConstructedTypePath path, HashSet<ISymbol> visited)
    {
        type = ArchitectureTypes.UnwrapNullable(type);

        var specifications = types.GetSpecifications(type).ToArray();
        if (specifications.Length > 0)
        {
            return specifications.All(types.IsAggregateRoot);
        }

        if (type.TypeKind == TypeKind.Error || type.SpecialType == SpecialType.System_Void
            || technicalTypes.Contains(type) || types.IsAggregateRoot(type) || types.IsDomainValue(type))
        {
            return true;
        }

        switch (type)
        {
            case IArrayTypeSymbol array:
                return IsAllowed(array.ElementType, path, visited);
            case IPointerTypeSymbol pointer:
                return IsAllowed(pointer.PointedAtType, path, visited);
            case INamedTypeSymbol named when ArchitectureTypes.Matches(named, genericTask)
                || ArchitectureTypes.Matches(named, genericValueTask):
                return IsAllowed(named.TypeArguments[0], path, visited);
        }

        var elements = types.GetCollectionElements(type, includeAsync: true).ToArray();
        if (elements.Length == 0)
        {
            return false;
        }

        if (!visited.Add(type))
        {
            return true;
        }

        if (!path.TryEnter(type))
        {
            return false;
        }

        var allowed = elements.All(element => IsAllowed(element, path, visited));
        path.Leave();
        return allowed;
    }
}
