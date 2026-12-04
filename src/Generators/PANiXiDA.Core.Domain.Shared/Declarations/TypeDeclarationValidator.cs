using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.Shared.Declarations;

internal static class TypeDeclarationValidator
{
    public static bool IsFirstDeclarationWithBaseList<T>(INamedTypeSymbol type, T declaration, CancellationToken cancellationToken)
        where T : TypeDeclarationSyntax
    {
        var first = type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(cancellationToken))
            .OfType<T>().First(item => item.BaseList is not null);
        return first.SyntaxTree == declaration.SyntaxTree && first.Span == declaration.Span;
    }

    public static (bool IsFileLocal, string TypeName, Location Location)? Validate(
        INamedTypeSymbol type,
        CancellationToken cancellationToken)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            foreach (var reference in current.DeclaringSyntaxReferences)
            {
                var syntax = (TypeDeclarationSyntax)reference.GetSyntax(cancellationToken);
                bool isFileLocal = syntax.Modifiers.Any(SyntaxKind.FileKeyword);
                if (isFileLocal || !syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
                {
                    return (isFileLocal, current.Name, syntax.Identifier.GetLocation());
                }
            }
        }

        return null;
    }
}
