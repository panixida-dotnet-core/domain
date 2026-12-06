using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PANiXiDA.Core.Domain.Shared.Diagnostics;
using PANiXiDA.Core.Domain.Shared.Declarations;
using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects;

/// <summary>
/// Generates equality components and string representations for partial value objects.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class ValueObjectGenerator : IIncrementalGenerator
{
    private const string ValueObjectName = "ValueObject";

    private const string FileLocalUnsupportedId = "PDOMAIN202";
    private const string FileLocalUnsupportedTitle = "File-local types cannot contain generated value objects";
    private const string FileLocalUnsupportedMessage = "Type '{0}' must not be file-local to generate value object methods";
    private const string ComponentsRequiredId = "PDOMAIN203";
    private const string ComponentsRequiredTitle = "Automatic equality requires stored properties";
    private const string ComponentsRequiredMessage = "Type '{0}' has no public read-only or init-only auto-properties; implement GetEqualityComponents explicitly";
    private const string CompilerGeneratedAttributeMetadataName = "System.Runtime.CompilerServices.CompilerGeneratedAttribute";

    private static readonly DiagnosticDescriptor FileLocalUnsupported = new(
        FileLocalUnsupportedId, FileLocalUnsupportedTitle,
        FileLocalUnsupportedMessage,
        DomainDiagnostics.Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ComponentsRequired = new(
        ComponentsRequiredId, ComponentsRequiredTitle,
        ComponentsRequiredMessage,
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
                FileLocalUnsupportedId => FileLocalUnsupported,
                ComponentsRequiredId => ComponentsRequired,
                _ => DomainDiagnostics.ValueObjectPartialRequired
            };
            generation.Emit(productionContext, descriptor);
        });
    }

    private static GenerationResult? CreateGeneration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (ValueObjectTarget.Find(declaration, context.SemanticModel, cancellationToken) is not { } target)
        {
            return null;
        }

        var (type, valueObjectType, generateEquality, generateToString) = target;
        if (TypeDeclarationValidator.Validate(type, cancellationToken) is { } error)
        {
            var descriptor = error.IsFileLocal ? FileLocalUnsupported : DomainDiagnostics.ValueObjectPartialRequired;
            return GenerationResult.Error(error.TypeName, descriptor.Id, error.Location);
        }

        var properties = generateEquality
            ? GetProperties(
                type,
                valueObjectType,
                context.SemanticModel.Compilation.GetTypesByMetadataName(CompilerGeneratedAttributeMetadataName),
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
