using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.Generators.ValueObjects;

/// <summary>
/// Generates equality components and string representations for partial value objects.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ValueObjectGenerator : IIncrementalGenerator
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

    internal static (INamedTypeSymbol Type, INamedTypeSymbol Base, bool GenerateEquality, bool GenerateToString)? FindTarget(
        ClassDeclarationSyntax declaration, SemanticModel model, CancellationToken cancellationToken)
    {
        var type = model.GetDeclaredSymbol(declaration, cancellationToken)!;
        var compilation = model.Compilation;
        var valueObjectType = compilation.GetTypeByMetadataName(ValueObjectMetadataName);
        if (type.IsAbstract || valueObjectType is null || !IsValueObject(type, valueObjectType))
        {
            return null;
        }

        var generatedCodeAttributes = compilation.GetTypesByMetadataName("System.CodeDom.Compiler.GeneratedCodeAttribute");
        bool generateEquality = !HasMethod(
            type,
            valueObjectType,
            "GetEqualityComponents",
            generatedCodeAttributes);
        bool generateToString = !HasMethod(
            type,
            valueObjectType,
            "ToString",
            generatedCodeAttributes);
        if ((!generateEquality && !generateToString)
            || (!generateEquality && !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
        {
            return null;
        }

        return TypeDeclarationValidator.IsFirstDeclarationWithBaseList(type, declaration, cancellationToken)
            ? (type, valueObjectType, generateEquality, generateToString) : null;
    }

    private static bool IsValueObject(
        INamedTypeSymbol type,
        INamedTypeSymbol valueObjectType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, valueObjectType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMethod(
        INamedTypeSymbol type,
        INamedTypeSymbol valueObjectType,
        string name,
        ImmutableArray<INamedTypeSymbol> generatedCodeAttributes)
    {
        for (var current = type;
             !SymbolEqualityComparer.Default.Equals(current, valueObjectType);
             current = current.BaseType!)
        {
            var method = current.GetMembers(name).OfType<IMethodSymbol>()
                .FirstOrDefault(member => member.MethodKind == MethodKind.Ordinary
                    && member.Arity == 0 && member.Parameters.Length == 0);
            if (method is not null)
            {
                if (SymbolEqualityComparer.Default.Equals(current, type))
                {
                    return true;
                }

                bool isGenerated = method.GetAttributes().Any(attribute =>
                    generatedCodeAttributes.Any(attributeType => SymbolEqualityComparer.Default.Equals(
                        attribute.AttributeClass,
                        attributeType))
                    && attribute.ConstructorArguments.Length > 0
                    && attribute.ConstructorArguments[0].Value is string tool && tool == GeneratorName);
                if (!isGenerated)
                {
                    return !method.IsAbstract;
                }
            }
        }

        return false;
    }

    private static List<IPropertySymbol> GetProperties(
        INamedTypeSymbol type,
        INamedTypeSymbol valueObjectType,
        ImmutableArray<INamedTypeSymbol> compilerGeneratedAttributes,
        CancellationToken cancellationToken)
    {
        var hierarchy = new Stack<INamedTypeSymbol>();
        for (var current = type;
             !SymbolEqualityComparer.Default.Equals(current, valueObjectType);
             current = current.BaseType!)
        {
            hierarchy.Push(current);
        }

        return
        [
            .. hierarchy.SelectMany(current => current.GetMembers().OfType<IPropertySymbol>()
                    .OrderBy(property => property.Locations[0].SourceTree?.FilePath, StringComparer.Ordinal)
                    .ThenBy(property => property.Locations[0].SourceSpan.Start)
                    .ThenBy(property => property.Name, StringComparer.Ordinal))
                .GroupBy(property => property.Name, StringComparer.Ordinal)
                .Select(group => group.Last())
                .Where(property => IsEqualityProperty(property, compilerGeneratedAttributes, cancellationToken))
        ];
    }

    private static bool IsEqualityProperty(
        IPropertySymbol property,
        ImmutableArray<INamedTypeSymbol> compilerGeneratedAttributes,
        CancellationToken cancellationToken)
    {
        property = property.PartialImplementationPart ?? property;

        if (property.IsStatic || property.IsIndexer || property.IsAbstract
            || property.GetMethod?.DeclaredAccessibility != Accessibility.Public
            || (property.SetMethod is not null && !property.SetMethod.IsInitOnly))
        {
            return false;
        }

        if (property.DeclaringSyntaxReferences.Length == 0)
        {
            return property.GetMethod.GetAttributes().Any(attribute =>
                compilerGeneratedAttributes.Any(attributeType => SymbolEqualityComparer.Default.Equals(
                    attribute.AttributeClass,
                    attributeType)));
        }

        return property.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(cancellationToken) is PropertyDeclarationSyntax { AccessorList: not null } syntax
            && syntax.AccessorList.Accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null));
    }
}
