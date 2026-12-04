using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects;

public sealed partial class ValueObjectGenerator
{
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
