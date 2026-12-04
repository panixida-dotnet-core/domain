using System.Text;

using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.Identifiers;

internal static class StronglyTypedIdSourceBuilder
{
    private const string ToStringDeclaration = "public override string ToString()";
    private const string ReturnPublicValue = "    return this.Value.ToString();";
    private const string ReturnFormattedValue = "    return FormatValue(this);";
    private const string FormatterDeclarationPrefix = "    static string FormatValue<";
    private const string FormatterParametersPrefix = ">(";
    private const string FormatterParameterSuffix = " id)";
    private const string ConstraintPrefix = "        where ";
    private const string ConstraintSeparator = " : ";
    private const string RefStructConstraintSuffix = ", allows ref struct";
    private const string ReturnInterfaceValue = "        return id.Value.ToString();";
    private const string IdentifierTypeParameterName = "TIdentifier";

    public static string Build(
        INamedTypeSymbol type,
        INamedTypeSymbol identifierType,
        bool hasPublicValue)
    {
        var (builder, depth) = TypeSourceBuilder.Begin(type);
        string indent = new(' ', (depth + 1) * 4);
        builder.Append(indent).AppendLine(GeneratedSourceFragments.InheritDocumentation);
        builder.Append(indent).AppendLine(ToStringDeclaration);
        builder.Append(indent).AppendLine(GeneratedSourceFragments.OpenBrace);
        if (hasPublicValue)
        {
            builder.Append(indent).AppendLine(ReturnPublicValue);
        }
        else
        {
            string parameterName = GetTypeParameterName(type);
            builder.Append(indent).AppendLine(ReturnFormattedValue);
            builder.AppendLine();
            builder.Append(indent).Append(FormatterDeclarationPrefix).Append(parameterName).Append(FormatterParametersPrefix)
                .Append(parameterName).AppendLine(FormatterParameterSuffix);
            builder.Append(indent).Append(ConstraintPrefix).Append(parameterName).Append(ConstraintSeparator)
                .Append(identifierType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).AppendLine(RefStructConstraintSuffix);
            builder.Append(indent).AppendLine(GeneratedSourceFragments.IndentedOpenBrace);
            builder.Append(indent).AppendLine(ReturnInterfaceValue);
            builder.Append(indent).AppendLine(GeneratedSourceFragments.IndentedCloseBrace);
        }

        builder.Append(indent).AppendLine(GeneratedSourceFragments.CloseBrace);
        return TypeSourceBuilder.Complete(builder, depth);
    }

    private static string GetTypeParameterName(INamedTypeSymbol type)
    {
        var names = new HashSet<string>();
        for (var current = type; current is not null; current = current.ContainingType)
        {
            names.Add(current.Name);
            names.UnionWith(current.TypeParameters.Select(parameter => parameter.Name));
        }

        var name = new StringBuilder(IdentifierTypeParameterName);
        while (names.Contains(name.ToString()))
        {
            name.Append('_');
        }

        return name.ToString();
    }
}
