using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

internal static class EnumerationValueMetadata
{
    private const string AttributeName = "global::PANiXiDA.Core.Domain.Enumerations.EnumerationValueAttribute";

    internal static IEnumerable<string> GetAttributes(INamedTypeSymbol type, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (var field in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (field is not { IsStatic: true, IsReadOnly: true, DeclaredAccessibility: Accessibility.Public }
                || !SymbolEqualityComparer.Default.Equals(field.Type, type)
                || field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                    is not VariableDeclaratorSyntax { Initializer.Value: { } initializer })
            {
                continue;
            }

            if (model.SyntaxTree != initializer.SyntaxTree)
            {
                model = model.Compilation.GetSemanticModel(initializer.SyntaxTree);
            }

            while (initializer is ParenthesizedExpressionSyntax parenthesized)
            {
                initializer = parenthesized.Expression;
            }

            if (model.GetOperation(initializer, cancellationToken) is IObjectCreationOperation creation
                && SymbolEqualityComparer.Default.Equals(creation.Type, type)
                && CreateAttribute(field.Name, creation) is { } attribute)
            {
                yield return attribute;
            }
        }
    }

    private static string? CreateAttribute(string memberName, IObjectCreationOperation creation)
    {
        string? displayName = null;
        int? rank = null;
        foreach (var argument in creation.Arguments)
        {
            switch (argument.Parameter)
            {
                case { Name: "displayName", Type.SpecialType: SpecialType.System_String }:
                    displayName = argument.Value.ConstantValue.Value as string;
                    break;
                case { Name: "rank" }:
                    rank = GetRank(argument.Value);
                    break;
            }
        }

        if (displayName is null && rank is null)
        {
            return null;
        }

        string label = displayName is null ? "null" : SymbolDisplay.FormatLiteral(displayName, quote: true);
        string order = rank.HasValue ? ", " + rank.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return $"[{AttributeName}({SymbolDisplay.FormatLiteral(memberName, quote: true)}, {label}{order})]";
    }

    private static int? GetRank(IOperation value)
    {
        if (value.Type?.SpecialType == SpecialType.System_Int32)
        {
            return value.ConstantValue.Value as int?;
        }

        if (value is IConversionOperation { Conversion.IsNullable: true, Type: INamedTypeSymbol target } conversion
            && target.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && target.TypeArguments[0].SpecialType == SpecialType.System_Int32
            && conversion.Operand.ConstantValue.Value is int or short or ushort or byte or sbyte or char)
        {
            return Convert.ToInt32(conversion.Operand.ConstantValue.Value, CultureInfo.InvariantCulture);
        }

        return null;
    }
}
