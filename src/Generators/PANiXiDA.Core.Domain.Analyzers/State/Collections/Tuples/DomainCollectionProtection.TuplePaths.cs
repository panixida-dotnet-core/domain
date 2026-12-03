using System.Collections.Immutable;
using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const string TupleItemNamePrefix = "Item";

    private static TupleWrite? ReadDeconstructionWrite(IOperation target, ImmutableArray<string> path)
    {
        var positions = new Stack<int>();
        var current = target;
        while (current.Parent is ITupleOperation tuple)
        {
            positions.Push(tuple.Elements.IndexOf(current));
            current = tuple;
        }

        if (current.Parent is not IDeconstructionAssignmentOperation assignment || assignment.Target != current)
        {
            return null;
        }

        var sourceType = assignment.Value.Type;
        var sourcePath = ImmutableArray.CreateBuilder<string>(positions.Count);
        foreach (var index in positions)
        {
            if (sourceType is not INamedTypeSymbol { IsTupleType: true } type || index >= type.TupleElements.Length)
            {
                return ReadUserDeconstructionWrite(assignment, target, path, positions);
            }

            var field = type.TupleElements[index];
            sourcePath.AddRange(GetTupleFieldPath(field));
            sourceType = field.Type;
        }

        return new TupleWrite(path, assignment, target, sourcePath.ToImmutable(), sourceType);
    }

    private static TupleWrite? ReadUserDeconstructionWrite(IDeconstructionAssignmentOperation assignment, IOperation target,
        ImmutableArray<string> path, Stack<int> positions)
    {
        var info = assignment.SemanticModel!.GetDeconstructionInfo((AssignmentExpressionSyntax)assignment.Syntax);
        IEnumerable<(ITypeSymbol? Type, DeconstructionInfo Info)> outputs = [(assignment.Value.Type, info)];
        foreach (var index in positions)
        {
            outputs = outputs.SelectMany(output => output.Info.Nested.AsSpan().ToArray().Skip(index).Take(1)
                .Select(nested => (ReadDeconstructionOutputType(output.Type, output.Info.Method, index), nested)));
        }

        return outputs.Select(output => (TupleWrite?)new TupleWrite(path, assignment, target, sourceType: output.Type,
            outputConversion: output.Info.Conversion.GetValueOrDefault().MethodSymbol)).FirstOrDefault();
    }

    private static ITypeSymbol? ReadDeconstructionOutputType(ITypeSymbol? type, IMethodSymbol? method, int index)
    {
        if (method is not null)
        {
            return method.Parameters[index].Type;
        }

        return ((INamedTypeSymbol)type!).TupleElements[index].Type;
    }

    private static ISymbol? ReadReferenceSymbol(IOperation operation) => operation switch
    {
        ILocalReferenceOperation local => local.Local,
        IParameterReferenceOperation parameter => parameter.Parameter,
        _ => null
    };

    private static (IOperation Root, ImmutableArray<string> Path) ReadTupleMemberPath(IOperation value)
    {
        var fields = new Stack<string>();
        while (value is IFieldReferenceOperation { Instance: { } receiver } reference)
        {
            if (reference.Field.CorrespondingTupleField is { } field)
            {
                foreach (var component in GetTupleFieldPath(field).Reverse())
                {
                    fields.Push(component);
                }
            }
            else if (reference.Field is { Name: TupleRest, ContainingType.IsTupleType: true })
            {
                fields.Push(TupleRest);
            }
            else
            {
                break;
            }

            value = receiver;
        }

        return (value, [.. fields]);
    }

    private static ImmutableArray<string> GetTupleFieldPath(IFieldSymbol field)
    {
        var name = GetTupleFieldName(field);
        var index = int.Parse(name.Substring(TupleItemNamePrefix.Length), CultureInfo.InvariantCulture) - 1;
        var item = TupleItemNamePrefix + (index % TupleRestOrdinal + 1).ToString(CultureInfo.InvariantCulture);
        return [.. Enumerable.Repeat(TupleRest, index / TupleRestOrdinal), item];
    }

    private static ITypeSymbol ReadTuplePathComponentType(INamedTypeSymbol tuple, string name) =>
        name == TupleRest ? tuple.TypeArguments[TupleRestOrdinal]
            : tuple.TupleElements.First(field => GetTupleFieldName(field) == name).Type;

    private static string GetTupleFieldName(IFieldSymbol field)
    {
        return (field.CorrespondingTupleField ?? field).Name;
    }
}
