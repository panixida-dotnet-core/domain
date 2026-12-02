using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool IsMemorySlice(IMethodSymbol method)
    {
        return method.Name == Slice && types.IsMemoryView(method.ContainingType);
    }

    private bool ExposesSliceElements(IInvocationOperation invocation)
    {
        return !HasEmptyLength(invocation, lengthOrdinal: 1)
            && (ReadMemoryElements(invocation) is { } elements
                ? elements.Any(ExposesUnprotectedCollection)
                : ExposesCopiedElements(invocation.Instance!));
    }

    private bool ExposesMemoryProjectionElements(IInvocationOperation invocation)
    {
        return !HasEmptyLength(invocation, lengthOrdinal: 2)
            && (ReadMemoryElements(invocation) is { } elements
                ? elements.Any(ExposesUnprotectedCollection)
                : ExposesCopiedElements(GetArgument(invocation, 0)));
    }

    private List<IOperation>? ReadMemoryElements(IOperation operation)
    {
        operation = ResolveProjectionSource(operation);
        if (operation is IConversionOperation conversion && PreservesCollectionElements(conversion))
        {
            return ReadMemoryElements(conversion.Operand);
        }

        if (operation.Type is not { } type || !types.IsMemoryView(type))
        {
            return ReadListElements(operation);
        }

        if (IsKnownEmpty(operation))
        {
            return [];
        }

        return operation switch
        {
            IObjectCreationOperation creation => ReadMemoryConstructorElements(creation),
            IInvocationOperation invocation => ReadMemoryInvocationElements(invocation),
            IPropertyReferenceOperation property when IsMemorySpan(property) => ReadMemoryElements(property.Instance!),
            _ => ReadListElements(operation)
        };
    }

    private List<IOperation>? ReadMemoryConstructorElements(IObjectCreationOperation creation)
    {
        if (creation.Arguments.IsEmpty)
        {
            return [];
        }

        if (creation.Arguments.Length == 1 && creation.Constructor!.OriginalDefinition.Parameters[0] is
            { RefKind: not RefKind.None, Type: ITypeParameterSymbol })
        {
            return [creation.Arguments[0].Value];
        }

        var source = creation.Arguments.First(argument => argument.Parameter!.Ordinal == 0).Value;
        return ReadMemoryRange(ReadListElements(source), creation.Arguments, offsetOrdinal: 1);
    }

    private List<IOperation>? ReadMemoryInvocationElements(IInvocationOperation invocation)
    {
        if (IsMemorySlice(invocation.TargetMethod))
        {
            return ReadMemoryRange(ReadMemoryElements(invocation.Instance!), invocation.Arguments, offsetOrdinal: 0);
        }

        return types.IsMemoryProjection(invocation.TargetMethod)
            ? ReadMemoryRange(ReadListElements(GetArgument(invocation, 0)), invocation.Arguments, offsetOrdinal: 1)
            : null;
    }

    private static List<IOperation>? ReadMemoryRange(
        List<IOperation>? elements, ImmutableArray<IArgumentOperation> arguments, int offsetOrdinal)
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
