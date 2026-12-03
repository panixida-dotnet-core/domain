using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.Shared.Declarations;

internal static class ValueObjectTarget
{
    internal const string GeneratorName = "PANiXiDA.Core.Domain.Generators.ValueObjectGenerator";
    private const string ValueObjectMetadataName = "PANiXiDA.Core.Domain.ValueObjects.ValueObject";

    internal static (INamedTypeSymbol Type, INamedTypeSymbol Base, bool GenerateEquality, bool GenerateToString)? Find(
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
            nameof(object.ToString),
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
}
