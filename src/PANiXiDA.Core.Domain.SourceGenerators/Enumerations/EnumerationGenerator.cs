using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

/// <summary>
/// Generates immutable value lists and lookup methods for partial enumeration types.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EnumerationGenerator : IIncrementalGenerator
{
    private const string EnumerationMetadataName = "PANiXiDA.Core.Domain.Enumerations.Enumeration`1";

    internal static readonly DiagnosticDescriptor PartialRequired = new(
        "PDOMAIN101",
        "Enumeration generation requires partial types",
        "Type '{0}' must be partial to generate enumeration values",
        DomainDiagnostics.Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The enumeration and all containing types must be partial so generated code can access their fields.");

    internal static readonly DiagnosticDescriptor FileLocalUnsupported = new(
        "PDOMAIN102",
        "File-local types cannot contain generated enumerations",
        "Type '{0}' must not be file-local to generate enumeration values",
        DomainDiagnostics.Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Generated source is emitted in another file and cannot extend file-local types.");

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var enumerations = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
            static (syntaxContext, cancellationToken) => CreateGeneration(syntaxContext, cancellationToken))
            .Where(static result => result.HasValue)
            .Select(static (result, _) => result!.Value);

        context.RegisterSourceOutput(enumerations, static (productionContext, generation) =>
        {
            var descriptor = generation.DiagnosticId == FileLocalUnsupported.Id ? FileLocalUnsupported : PartialRequired;
            generation.Emit(productionContext, descriptor);
        });
    }

    private static GenerationResult? CreateGeneration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (FindTarget((ClassDeclarationSyntax)context.Node, context.SemanticModel, cancellationToken) is not { } type)
        {
            return null;
        }

        var declarationError = TypeDeclarationValidator.Validate(
            type,
            PartialRequired,
            FileLocalUnsupported,
            cancellationToken);
        if (declarationError.HasValue)
        {
            return declarationError;
        }

        string source = EnumerationSourceBuilder.Build(type);
        return GenerationResult.Success(TypeSourceBuilder.GetHintName(type, "Enumeration"), source);
    }

    internal static INamedTypeSymbol? FindTarget(ClassDeclarationSyntax declaration, SemanticModel model, CancellationToken cancellationToken)
    {
        var type = model.GetDeclaredSymbol(declaration, cancellationToken)!;
        var enumerationType = model.Compilation.GetTypeByMetadataName(EnumerationMetadataName);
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
