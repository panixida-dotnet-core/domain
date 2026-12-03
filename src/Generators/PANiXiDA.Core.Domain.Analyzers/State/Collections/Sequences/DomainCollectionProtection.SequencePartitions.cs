using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private const string IndexMetadataName = "System.Index";
    private const string IndexStartMemberName = "Start";

    private List<IOperation>? ReadPartitionElements(IInvocationOperation invocation)
    {
        if (IsEmptyPartition(invocation))
        {
            return [];
        }

        if (ReadRepeatedSequence(invocation) is { } repeated)
        {
            return repeated.Count switch
            {
                0 => [],
                1 => [repeated.Element],
                _ => null
            };
        }

        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements
            || ReadPartitionRange(invocation, elements.Count) is not { } range)
        {
            return null;
        }

        var (start, length) = range;
        return elements.GetRange(start, length);
    }

    private static bool IsEmptyPartition(IInvocationOperation invocation)
    {
        return GetArgument(invocation, 1).ConstantValue.Value is int count && count <= 0
            && invocation.TargetMethod.Name is nameof(Enumerable.Take) or CollectionMethodNames.TakeLast;
    }

    private (IOperation Element, int Count)? ReadRepeatedSequence(IOperation source)
    {
        source = ResolveConditionalAccess(source);
        if (source is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadRepeatedSequence(conversion.Operand);
        }

        if (source is not IInvocationOperation invocation)
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (types.IsEnumerableRepeat(method))
        {
            return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) is int count
                ? (GetArgument(invocation, 0), Math.Max(0, count))
                : null;
        }

        if (types.IsEnumerableSelection(method) && method.Name != nameof(Enumerable.OfType)
            && ReadRepeatedSequence(GetArgument(invocation, 0)) is { } repeated
            && ReadPartitionRange(invocation, repeated.Count) is { } range)
        {
            return (repeated.Element, range.Count);
        }

        return null;
    }

    private static (int Start, int Count)? ReadPartitionRange(IInvocationOperation invocation, int length)
    {
        var bound = GetArgument(invocation, 1);
        if (bound.ConstantValue.Value is int count)
        {
            return GetPartitionRange(invocation.TargetMethod.Name, length, count);
        }

        if (bound is not IRangeOperation range)
        {
            return null;
        }

        var start = ReadRangeEndpoint(range.LeftOperand, length, defaultValue: 0);
        var end = ReadRangeEndpoint(range.RightOperand, length, defaultValue: length);
        return start is int first && end is int last ? (first, Math.Max(0, last - first)) : null;
    }

    private static int? ReadRangeEndpoint(IOperation? endpoint, int length, int defaultValue)
    {
        if (endpoint is null)
        {
            return defaultValue;
        }

        return ReadIndexPosition(endpoint, length) is long position
            ? (int)Math.Max(0L, Math.Min(length, position))
            : null;
    }

    private static long? ReadIndexPosition(IOperation index, int length)
    {
        var indexType = index.SemanticModel!.Compilation.GetTypeByMetadataName(IndexMetadataName);
        if (!SymbolEqualityComparer.Default.Equals(index.Type, indexType))
        {
            return null;
        }

        return index switch
        {
            IUnaryOperation { Operand.ConstantValue.Value: int distance } => length - (long)Math.Max(0, distance),
            IConversionOperation { Operand.ConstantValue.Value: int offset } => Math.Max(0, offset),
            IObjectCreationOperation creation => ReadIndexConstructor(creation, length),
            IPropertyReferenceOperation property when SymbolEqualityComparer.Default.Equals(property.Property.ContainingType, indexType) =>
                property.Property.Name == IndexStartMemberName ? 0 : length,
            _ => null
        };
    }

    private static long? ReadIndexConstructor(IObjectCreationOperation creation, int length)
    {
        if (ReadRangeBound(creation.Arguments, ordinal: 0, defaultValue: 0) is not int offset)
        {
            return null;
        }

        var fromEnd = creation.Arguments.FirstOrDefault(argument => argument.Parameter!.Ordinal == 1);
        return fromEnd is null ? offset : fromEnd.Value.ConstantValue.Value switch
        {
            true => length - (long)offset,
            false => offset,
            _ => null
        };
    }

    private static (int Start, int Count) GetPartitionRange(string methodName, int length, int count)
    {
        count = Math.Min(Math.Max(count, 0), length);
        return methodName switch
        {
            nameof(Enumerable.Skip) => (count, length - count),
            nameof(Enumerable.Take) => (0, count),
            CollectionMethodNames.SkipLast => (0, length - count),
            _ => (length - count, count)
        };
    }

    private bool ExposesSelectedElements(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == nameof(Enumerable.OfType))
        {
            return ExposesTypeFilteredSource(source, UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]));
        }

        if (ReadRepeatedSequence(invocation) is { } repeated)
        {
            return repeated.Count != 0 && ExposesUnprotectedCollection(repeated.Element);
        }

        return ReadPartitionElements(invocation) is { } elements
            ? elements.Any(ExposesUnprotectedCollection)
            : ExposesCopiedElements(source);
    }
}
