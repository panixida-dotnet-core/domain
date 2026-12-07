using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Shared.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

internal static class EnumerationCache
{
    internal static bool Matches(IFieldSymbol field, ArchitectureTypes types, CancellationToken token) =>
        field is { DeclaredAccessibility: Accessibility.Private, IsReadOnly: true }
        && types.IsLazy(field.Type)
        && types.IsEnumeration(field.ContainingType)
        && field.GetAttributes().Any(attribute => types.IsGeneratedCodeAttribute(attribute)
            && Equals(attribute.ConstructorArguments.FirstOrDefault().Value, EnumerationNames.CacheGenerator))
        && MatchesLookupCache(field, token);

    private static bool MatchesLookupCache(IFieldSymbol field, CancellationToken token)
    {
        if (!MatchesName(field.Name, EnumerationNames.CacheField)
            || ((INamedTypeSymbol)field.Type).TypeArguments[0] is not INamedTypeSymbol
            { TypeKind: TypeKind.Class, IsSealed: true, DeclaredAccessibility: Accessibility.Private } holder
            || !MatchesName(holder.Name, EnumerationNames.CacheType)
            || !SymbolEqualityComparer.Default.Equals(holder.ContainingType, field.ContainingType))
        {
            return false;
        }

        return field.DeclaringSyntaxReferences.Any(declaration =>
            SourceDeclarations.HasGeneratedHeader(declaration.SyntaxTree, token)
            && holder.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == declaration.SyntaxTree)
            && HasLookup(field, declaration.SyntaxTree, token));
    }

    private static bool MatchesName(string name, string generatedName) =>
        name.StartsWith(generatedName, StringComparison.Ordinal) && name.Skip(generatedName.Length).All(character => character == '_');

    private static bool HasLookup(IFieldSymbol field, SyntaxTree tree, CancellationToken token)
    {
        var access = SyntaxFactory.ParseExpression($"{field.Name}.{nameof(Lazy<object>.Value)}.{EnumerationNames.AllValuesProperty}");
        return field.ContainingType.GetMembers(EnumerationNames.GetAllMethod).OfType<IMethodSymbol>()
            .SelectMany(method => method.DeclaringSyntaxReferences)
            .Where(declaration => declaration.SyntaxTree == tree)
            .Select(declaration => declaration.GetSyntax(token))
            .OfType<MethodDeclarationSyntax>()
            .Select(method => method.ExpressionBody)
            .OfType<ArrowExpressionClauseSyntax>()
            .Any(body => SyntaxFactory.AreEquivalent(body.Expression, access));
    }
}
