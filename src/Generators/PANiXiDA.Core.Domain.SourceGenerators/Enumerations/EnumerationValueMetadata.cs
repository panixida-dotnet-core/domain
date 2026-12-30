using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

internal static class EnumerationValueMetadata
{
    private const string AttributeName = "PANiXiDA.Core.Domain.Enumerations.EnumerationValueAttribute";

    internal static IEnumerable<string> GetAttributes(INamedTypeSymbol type, SemanticModel model, CancellationToken cancellationToken)
    {
        var attributeType = model.Compilation.GetTypeByMetadataName(AttributeName);
        if (attributeType is null)
        {
            yield break;
        }

        bool supportsId = attributeType.GetMembers("Id").OfType<IPropertySymbol>()
            .Any(property => property.Type.SpecialType == SpecialType.System_Int32
                && property.SetMethod?.DeclaredAccessibility == Accessibility.Public);
        var declarations = type.GetMembers().OfType<IFieldSymbol>()
            .Where(field => field is { IsStatic: true, IsReadOnly: true, DeclaredAccessibility: Accessibility.Public }
                && SymbolEqualityComparer.Default.Equals(field.Type, type))
            .SelectMany(field => field.DeclaringSyntaxReferences);

        foreach (var declaration in declarations)
        {
            if (declaration.GetSyntax(cancellationToken) is not VariableDeclaratorSyntax { Initializer.Value: { } initializer } variable)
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
                && CreateAttribute(variable.Identifier.ValueText, creation, supportsId) is { } attribute)
            {
                yield return attribute;
            }
        }
    }

    private static string? CreateAttribute(string memberName, IObjectCreationOperation creation, bool supportsId)
    {
        int? id = null;
        string? displayName = null;
        int? rank = null;
        foreach (var argument in creation.Arguments)
        {
            switch (argument.Parameter)
            {
                case { Name: "id", Type.SpecialType: SpecialType.System_Int32 } when supportsId:
                    id = argument.Value.ConstantValue.Value as int?;
                    break;
                case { Name: "displayName", Type.SpecialType: SpecialType.System_String }:
                    displayName = argument.Value.ConstantValue.Value as string;
                    break;
                case { Name: "rank" } parameter:
                    rank = GetRank(parameter.Type, argument.Value);
                    break;
            }
        }

        if (id is null && displayName is null && rank is null)
        {
            return null;
        }

        string label = displayName is null ? "null" : SymbolDisplay.FormatLiteral(displayName, quote: true);
        string order = rank.HasValue ? ", " + rank.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        string identifier = id.HasValue ? ", Id = " + id.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
        return $"[global::{AttributeName}({SymbolDisplay.FormatLiteral(memberName, quote: true)}, {label}{order}{identifier})]";
    }

    private static int? GetRank(ITypeSymbol parameterType, IOperation value)
    {
        if (parameterType.SpecialType == SpecialType.System_Int32)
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
