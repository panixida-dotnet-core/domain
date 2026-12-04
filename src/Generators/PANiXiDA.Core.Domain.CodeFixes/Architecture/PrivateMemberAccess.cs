using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture;

internal static class PrivateMemberAccess
{
    internal static bool HasDynamicAccess(Compilation compilation, ISymbol member, CancellationToken token)
    {
        var scope = member.ContainingType;
        while (scope.ContainingType is { } outer)
        {
            scope = outer;
        }

        foreach (var declaration in scope.DeclaringSyntaxReferences)
        {
            var root = declaration.GetSyntax(token);
            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            if (root.DescendantNodes().OfType<SimpleNameSyntax>().Any(name =>
                name.Identifier.ValueText == member.Name && model.GetOperation(name.Parent!, token) is IDynamicMemberReferenceOperation))
            {
                return true;
            }
        }

        return false;
    }
}
