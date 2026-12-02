using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects;

/// <summary>
/// Generates equality components and string representations for partial value objects.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class ValueObjectGenerator : IIncrementalGenerator
{
    internal const string GeneratorName = "PANiXiDA.Core.Domain.Generators.ValueObjectGenerator";
    private const string ValueObjectName = "ValueObject";
    private const string ValueObjectMetadataName = "PANiXiDA.Core.Domain.ValueObjects.ValueObject";

    internal static readonly DiagnosticDescriptor PartialRequired = new(
        "PDOMAIN201", "Value object generation requires partial types",
        "Type '{0}' must be partial to generate value object methods",
        DomainDiagnostics.Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor FileLocalUnsupported = new(
        "PDOMAIN202", "File-local types cannot contain generated value objects",
        "Type '{0}' must not be file-local to generate value object methods",
        DomainDiagnostics.Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ComponentsRequired = new(
        "PDOMAIN203", "Automatic equality requires stored properties",
        "Type '{0}' has no public read-only or init-only auto-properties; implement GetEqualityComponents explicitly",
        DomainDiagnostics.Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var valueObjects = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (syntaxContext, cancellationToken) => CreateGeneration(syntaxContext, cancellationToken))
            .Where(static result => result.HasValue)
            .Select(static (result, _) => result!.Value);

        context.RegisterSourceOutput(valueObjects, static (productionContext, generation) =>
        {
            var descriptor = generation.DiagnosticId switch
            {
                "PDOMAIN202" => FileLocalUnsupported,
                "PDOMAIN203" => ComponentsRequired,
                _ => PartialRequired
            };
            generation.Emit(productionContext, descriptor);
        });
    }

    private static GenerationResult? CreateGeneration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (FindTarget(declaration, context.SemanticModel, cancellationToken) is not { } target)
        {
            return null;
        }

        var (type, valueObjectType, generateEquality, generateToString) = target;
        var declarationError = TypeDeclarationValidator.Validate(type, PartialRequired, FileLocalUnsupported, cancellationToken);
        if (declarationError.HasValue)
        {
            return declarationError;
        }

        var properties = generateEquality
            ? GetProperties(
                type,
                valueObjectType,
                context.SemanticModel.Compilation.GetTypesByMetadataName("System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
                cancellationToken)
            : [];
        if (generateEquality && properties.Count == 0)
        {
            return GenerationResult.Error(type.Name, ComponentsRequired.Id, declaration.Identifier.GetLocation());
        }

        string source = ValueObjectSourceBuilder.Build(type, properties, generateEquality, generateToString);
        return GenerationResult.Success(TypeSourceBuilder.GetHintName(type, ValueObjectName), source);
    }
}
