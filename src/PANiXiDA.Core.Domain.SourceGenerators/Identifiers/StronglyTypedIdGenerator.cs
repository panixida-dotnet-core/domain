using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.Identifiers;

/// <summary>
/// Generates string representations for partial strongly typed identifier structs.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class StronglyTypedIdGenerator : IIncrementalGenerator
{
    private const string IdentifierName = "StronglyTypedId";
    private const string IdentifierMetadataName = "PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId";

    internal static readonly DiagnosticDescriptor PartialRequired = new(
        "PDOMAIN301",
        "Identifier generation requires partial types",
        "Type '{0}' must be partial to generate the identifier string representation",
        DomainDiagnostics.Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor FileLocalUnsupported = new(
        "PDOMAIN302",
        "File-local types cannot contain generated identifiers",
        "Type '{0}' must not be file-local to generate the identifier string representation",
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
            var descriptor = generation.DiagnosticId == FileLocalUnsupported.Id ? FileLocalUnsupported : PartialRequired;
            generation.Emit(productionContext, descriptor);
        });
    }

    private static GenerationResult? CreateGeneration(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (FindTarget((TypeDeclarationSyntax)context.Node, context.SemanticModel, cancellationToken) is not { } target)
        {
            return null;
        }

        var (type, identifierType) = target;
        var declarationError = TypeDeclarationValidator.Validate(
            type,
            PartialRequired,
            FileLocalUnsupported,
            cancellationToken);
        if (declarationError.HasValue)
        {
            return declarationError;
        }

        var valueProperty = identifierType.GetMembers("Value").OfType<IPropertySymbol>().Single();
        var implementation = type.FindImplementationForInterfaceMember(valueProperty) as IPropertySymbol;
        bool hasPublicValue = implementation is { DeclaredAccessibility: Accessibility.Public, ContainingType.TypeKind: TypeKind.Struct }
            && implementation.ExplicitInterfaceImplementations.IsEmpty;
        string source = StronglyTypedIdSourceBuilder.Build(type, identifierType, hasPublicValue);
        return GenerationResult.Success(TypeSourceBuilder.GetHintName(type, IdentifierName), source);
    }

    internal static (INamedTypeSymbol Type, INamedTypeSymbol Interface)? FindTarget(TypeDeclarationSyntax declaration, SemanticModel model,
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
        return type.GetMembers("ToString").OfType<IMethodSymbol>().Any(method =>
            !method.IsImplicitlyDeclared && method.MethodKind == MethodKind.Ordinary
            && method.Arity == 0 && method.Parameters.IsEmpty);
    }
}
