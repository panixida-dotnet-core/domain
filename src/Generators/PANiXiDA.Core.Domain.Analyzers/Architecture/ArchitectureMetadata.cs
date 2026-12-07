using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

internal sealed class ArchitectureMetadata
{
    private readonly CSharpCompilation compilation;

    internal ArchitectureMetadata(CSharpCompilation compilation)
    {
        this.compilation = compilation.WithOptions(compilation.Options.WithMetadataImportOptions(MetadataImportOptions.All));
        Types = new ArchitectureTypes(this.compilation);
        Scalars = new ImmutableScalars(this.compilation);
    }

    internal ArchitectureTypes Types { get; }

    internal ImmutableScalars Scalars { get; }

    internal INamedTypeSymbol ResolveType(SyntaxReference declaration, CancellationToken token) =>
        (INamedTypeSymbol)compilation.GetSemanticModel(declaration.SyntaxTree).GetDeclaredSymbol(declaration.GetSyntax(token), token)!;
}
