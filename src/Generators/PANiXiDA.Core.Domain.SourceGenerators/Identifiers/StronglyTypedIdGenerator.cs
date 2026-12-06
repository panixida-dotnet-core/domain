using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PANiXiDA.Core.Domain.Shared.Diagnostics;
using PANiXiDA.Core.Domain.Shared.Declarations;
using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.Identifiers;

/// <summary>
/// Generates string representations for partial strongly typed identifier structs.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class StronglyTypedIdGenerator : IIncrementalGenerator
{
    private const string IdentifierName = "StronglyTypedId";

    private const string FileLocalUnsupportedId = "PDOMAIN302";
    private const string FileLocalUnsupportedTitle = "File-local types cannot contain generated identifiers";
    private const string FileLocalUnsupportedMessage = "Type '{0}' must not be file-local to generate the identifier string representation";
    private const string ValuePropertyName = "Value";

    private static readonly DiagnosticDescriptor FileLocalUnsupported = new(
        FileLocalUnsupportedId,
        FileLocalUnsupportedTitle,
        FileLocalUnsupportedMessage,
        DomainDiagnostics.Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var identifiers = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is TypeDeclarationSyntax { BaseList: not null } declaration
                    && declaration.Modifiers.Any(SyntaxKind.PartialKeyword),
                static (syntaxContext, cancellationToken) => CreateGeneration(syntaxContext, cancellationToken))
            .Where(static result => result.HasValue)
            .Select(static (result, _) => result!.Value);

        context.RegisterSourceOutput(identifiers, static (productionContext, generation) =>
        {
            var descriptor = generation.DiagnosticId == FileLocalUnsupported.Id ? FileLocalUnsupported : DomainDiagnostics.StronglyTypedIdPartialRequired;
            generation.Emit(productionContext, descriptor);
        });
    }

    private static GenerationResult? CreateGeneration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (StronglyTypedIdTarget.Find((TypeDeclarationSyntax)context.Node, context.SemanticModel, cancellationToken) is not { } target)
        {
            return null;
        }

        var (type, identifierType) = target;
        if (TypeDeclarationValidator.Validate(type, cancellationToken) is { } error)
        {
            var descriptor = error.IsFileLocal ? FileLocalUnsupported : DomainDiagnostics.StronglyTypedIdPartialRequired;
            return GenerationResult.Error(error.TypeName, descriptor.Id, error.Location);
        }

        var valueProperty = identifierType.GetMembers(ValuePropertyName).OfType<IPropertySymbol>().Single();
        var implementation = type.FindImplementationForInterfaceMember(valueProperty) as IPropertySymbol;
        bool hasPublicValue = implementation is { DeclaredAccessibility: Accessibility.Public, ContainingType.TypeKind: TypeKind.Struct }
            && implementation.ExplicitInterfaceImplementations.IsEmpty;
        string source = StronglyTypedIdSourceBuilder.Build(type, identifierType, hasPublicValue);
        return GenerationResult.Success(TypeSourceBuilder.GetHintName(type, IdentifierName), source);
    }
}
