using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using PANiXiDA.Core.Domain.Shared.Declarations;
using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects;

internal static class ValueObjectSourceBuilder
{
    private const string GeneratedCodeAttributePrefix = "[global::System.CodeDom.Compiler.GeneratedCode(";
    private const string GeneratedCodeAttributeSuffix = ", \"1.0\")]";
    private const string EqualityComponentYieldPrefix = "    yield return this.@";
    private const string EqualityComponentsDeclaration =
        "protected override global::System.Collections.Generic.IEnumerable<object?> " + ValueObjectNames.EqualityComponentsMethod + "()";

    public static string Build(
        INamedTypeSymbol type,
        IReadOnlyList<IPropertySymbol> properties,
        bool generateEquality,
        bool generateToString)
    {
        var (builder, depth) = TypeSourceBuilder.Begin(type);
        string indent = new(' ', (depth + 1) * 4);
        if (generateEquality)
        {
            builder.Append(indent).AppendLine(GeneratedSourceFragments.InheritDocumentation);
            builder.Append(indent).Append(GeneratedCodeAttributePrefix)
                .Append(SymbolDisplay.FormatLiteral(ValueObjectNames.Generator, quote: true)).AppendLine(GeneratedCodeAttributeSuffix);
            builder.Append(indent).AppendLine(EqualityComponentsDeclaration);
            builder.Append(indent).AppendLine(GeneratedSourceFragments.OpenBrace);
            foreach (var property in properties)
            {
                builder.Append(indent).Append(EqualityComponentYieldPrefix).Append(property.Name).AppendLine(GeneratedSourceFragments.StatementEnd);
            }

            builder.Append(indent).AppendLine(GeneratedSourceFragments.CloseBrace);
        }

        if (generateToString)
        {
            if (generateEquality)
            {
                builder.AppendLine();
            }

            builder.Append(indent).AppendLine(GeneratedSourceFragments.InheritDocumentation);
            builder.Append(indent).Append(GeneratedCodeAttributePrefix)
                .Append(SymbolDisplay.FormatLiteral(ValueObjectNames.Generator, quote: true)).AppendLine(GeneratedCodeAttributeSuffix);
            string componentNames = string.Join(GeneratedSourceFragments.CommaSeparator, properties.Select(property => SymbolDisplay.FormatLiteral(property.Name, quote: true)));
            string source = $$"""
                public override string ToString()
                {
                    global::System.ReadOnlySpan<string> componentNames = [{{componentNames}}];
                    var builder = new global::System.Text.StringBuilder({{SymbolDisplay.FormatLiteral(type.Name, quote: true)}}).Append(" {");
                    int index = 0;
                    foreach (var component in this.{{ValueObjectNames.EqualityComponentsMethod}}())
                    {
                        builder.Append(index == 0 ? " " : ", ");
                        if (index < componentNames.Length)
                        {
                            builder.Append(componentNames[index]);
                        }
                        else
                        {
                            builder.Append('[').Append(index.ToString(global::System.Globalization.CultureInfo.InvariantCulture)).Append(']');
                        }

                        builder.Append(" = ").Append(component is null
                            ? "null"
                            : global::System.Convert.ToString(component, global::System.Globalization.CultureInfo.InvariantCulture));
                        index++;
                    }

                    return builder.Append(" }").ToString();
                }
                """;
            foreach (string line in source.Replace(GeneratedSourceFragments.WindowsLineEnding, GeneratedSourceFragments.UnixLineEnding).Split('\n'))
            {
                builder.Append(indent).AppendLine(line);
            }
        }

        return TypeSourceBuilder.Complete(builder, depth);
    }
}
