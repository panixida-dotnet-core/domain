using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private IEnumerable<IOperation> ReadArrayInitializerElements(
        IArrayInitializerOperation initializer, ImmutableArray<IOperation> indices, int dimension)
    {
        return SelectIndexedElements(initializer.ElementValues, indices[dimension]).SelectMany(element =>
            element is IArrayInitializerOperation nested && dimension + 1 < indices.Length
                ? ReadArrayInitializerElements(nested, indices, dimension + 1) : [element]);
    }

    private IEnumerable<T> SelectIndexedElements<T>(IReadOnlyList<T> values, IOperation index)
    {
        index = ResolveProjectionValue(index);
        if (!index.ConstantValue.HasValue)
        {
            return ReadIndexPosition(index, values.Count) is long known ? SelectPosition(values, known) : values;
        }

        return SelectPosition(values, ReadIntegralIndex(index.ConstantValue.Value) ?? -1);
    }

    private static long? ReadIntegralIndex(object? constant)
    {
        return constant switch
        {
            int value => (long)value,
            uint value => value,
            long value => value,
            ulong value when value <= long.MaxValue => (long)value,
            _ => null
        };
    }

    private static IEnumerable<T> SelectPosition<T>(IReadOnlyList<T> values, long position)
    {
        return position >= 0 && position < values.Count ? [values[(int)position]] : [];
    }

    private static List<T>? ReadCollectionRange<T>(List<T>? elements, ImmutableArray<IArgumentOperation> arguments, int offsetOrdinal)
    {
        if (elements is null || ReadRangeBound(arguments, offsetOrdinal, 0) is not int offset)
        {
            return null;
        }

        if (offset < 0 || offset > elements.Count)
        {
            return [];
        }

        var remaining = elements.Count - offset;
        if (ReadRangeBound(arguments, offsetOrdinal + 1, remaining) is not int count)
        {
            return null;
        }

        return count >= 0 && count <= remaining ? elements.GetRange(offset, count) : [];
    }

    private static int? ReadRangeBound(ImmutableArray<IArgumentOperation> arguments, int ordinal, int defaultValue)
    {
        if (FindArgumentValue(arguments, ordinal) is not { } argument)
        {
            return defaultValue;
        }

        return argument.ConstantValue is { HasValue: true, Value: int value } ? value : null;
    }

    private static bool HasEmptyLength(IInvocationOperation invocation, int lengthOrdinal)
    {
        return invocation.Arguments.Any(argument => argument.Parameter!.Ordinal == lengthOrdinal
            && argument.Value.ConstantValue is { HasValue: true, Value: var length } && Equals(length, 0));
    }
}
