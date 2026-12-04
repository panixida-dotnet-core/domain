using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private IOperation? ReadTupleElement(IFieldReferenceOperation reference)
    {
        var field = reference.Field;
        if (reference.Instance is not { } instance || field.CorrespondingTupleField is not { } tupleField)
        {
            return null;
        }

        var tuple = UnwrapTupleConversions(instance);
        if (tuple is IObjectCreationOperation creation && ReadTupleInitializerElement(creation, tupleField.Name) is { } replacement)
        {
            return replacement;
        }

        var elements = ReadTupleElements(tuple);
        if (elements.IsDefaultOrEmpty)
        {
            return null;
        }

        var fields = field.ContainingType.TupleElements;
        var count = Math.Min(fields.Length, elements.Length);
        for (var position = 0; position < count; position++)
        {
            var candidate = fields[position].CorrespondingTupleField!;
            if (candidate.Name == tupleField.Name)
            {
                return elements[position];
            }
        }

        return null;
    }

    private static IOperation? ReadTupleInitializerElement(IObjectCreationOperation creation, string name)
    {
        return creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>().LastOrDefault(assignment =>
            assignment.Target is IFieldReferenceOperation target && GetTupleFieldName(target.Field) == name)?.Value;
    }

    private IEnumerable<TuplePayload> ReadTupleConstructionPayloads(IObjectCreationOperation creation, INamedTypeSymbol tupleType,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var leading = tupleType.TupleElements.Take(TupleRestOrdinal).SelectMany((field, ordinal) =>
            ReadTupleConstructionField(creation, GetTupleFieldName(field), ordinal, path, snapshots));
        var rest = ReadTupleInitializerElement(creation, TupleRest) ?? FindArgumentValue(creation.Arguments, TupleRestOrdinal);
        return rest is null ? leading : leading.Concat(ReadTuplePayloads(rest, path.Add(TupleRest), snapshots));
    }

    private IEnumerable<TuplePayload> ReadTupleConstructionField(IObjectCreationOperation creation, string name, int ordinal,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var value = ReadTupleInitializerElement(creation, name) ?? FindArgumentValue(creation.Arguments, ordinal);
        return value is null ? [] : ReadTuplePayloads(value, path.Add(name), snapshots);
    }

    private ImmutableArray<IOperation> ReadTupleElements(IOperation value)
    {
        return UnwrapTupleConversions(value) switch
        {
            ITupleOperation tuple => tuple.Elements,
            IObjectCreationOperation { Type: INamedTypeSymbol { IsTupleType: true } } creation =>
                ReadTupleConstructorElements(creation),
            IFieldReferenceOperation reference when ReadTupleElement(reference) is { } element => ReadTupleElements(element),
            _ => default
        };
    }

    private IOperation UnwrapTupleConversions(IOperation value)
    {
        value = ResolveProjectionSource(value);
        while (GetTupleConversion(value) is { } conversion)
        {
            value = ResolveProjectionSource(conversion.Operand);
        }

        return value;
    }

    private static IConversionOperation? GetTupleConversion(IOperation value)
    {
        return value is IConversionOperation { OperatorMethod: null, Operand.Type.IsTupleType: true } conversion
            ? conversion
            : null;
    }

    private ImmutableArray<IOperation> ReadTupleConstructorElements(IObjectCreationOperation creation)
    {
        var arguments = creation.Arguments.OrderBy(argument => argument.Parameter!.Ordinal)
            .Select(argument => argument.Value).ToImmutableArray();
        if (arguments.Length != 8)
        {
            return arguments;
        }

        var rest = ReadTupleElements(arguments[7]);
        var first = arguments.RemoveAt(7);
        return rest.IsDefault ? first : first.AddRange(rest);
    }

    private bool ExposesTupleCreation(IObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        if (ExposesInitializer(creation.Initializer, replaced))
        {
            return true;
        }

        var overwritten = WithAssignedMembers(replaced, creation.Initializer);
        return creation.Arguments.Any(argument => !overwritten.OfType<IFieldSymbol>().Any(field =>
                string.Equals(GetTupleFieldName(field), argument.Parameter!.Name, StringComparison.OrdinalIgnoreCase))
            && ExposesUnprotectedCollection(argument.Value));
    }
}
