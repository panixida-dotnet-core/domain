using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PANiXiDA.Core.Domain.Shared.Diagnostics;
using PANiXiDA.Core.Domain.Shared.Declarations;
using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

/// <summary>
/// Generates immutable value lists and lookup methods for partial enumeration types.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class EnumerationGenerator : IIncrementalGenerator
{
    private const string FileLocalUnsupportedId = "PDOMAIN102";
    private const string FileLocalUnsupportedTitle = "File-local types cannot contain generated enumerations";
    private const string FileLocalUnsupportedMessage = "Type '{0}' must not be file-local to generate enumeration values";
    private const string FileLocalUnsupportedDescription = "Generated source is emitted in another file and cannot extend file-local types.";
    private const string EnumerationHintSuffix = "Enumeration";

    private static readonly DiagnosticDescriptor FileLocalUnsupported = new(
        FileLocalUnsupportedId,
        FileLocalUnsupportedTitle,
        FileLocalUnsupportedMessage,
        DomainDiagnostics.Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: FileLocalUnsupportedDescription);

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
            var descriptor = generation.DiagnosticId == FileLocalUnsupported.Id ? FileLocalUnsupported : DomainDiagnostics.EnumerationPartialRequired;
            generation.Emit(productionContext, descriptor);
        });
    }

    private static GenerationResult? CreateGeneration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (EnumerationTarget.Find((ClassDeclarationSyntax)context.Node, context.SemanticModel, cancellationToken) is not { } type)
        {
            return null;
        }

        if (TypeDeclarationValidator.Validate(type, cancellationToken) is { } error)
        {
            var descriptor = error.IsFileLocal ? FileLocalUnsupported : DomainDiagnostics.EnumerationPartialRequired;
            return GenerationResult.Error(error.TypeName, descriptor.Id, error.Location);
        }

        var attributes = EnumerationValueMetadata.GetAttributes(type, context.SemanticModel, cancellationToken);
        string source = EnumerationSourceBuilder.Build(type, attributes);
        return GenerationResult.Success(TypeSourceBuilder.GetHintName(type, EnumerationHintSuffix), source);
    }
}
