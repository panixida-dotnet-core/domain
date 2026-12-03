using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static IEnumerable<IOperation> ReadValueAlternatives(IOperation value,
        Func<IParameterSymbol, BoundConstant?>? readConstant)
    {
        return value switch
        {
            IConversionOperation { IsTryCast: true } conversion => ReadTryCastValues(conversion, readConstant),
            IConversionOperation conversion when PreservesValue(conversion) => ReadValueAlternatives(conversion.Operand, readConstant),
            IConditionalOperation conditional => ReadConditionalValues(conditional, readConstant),
            ICoalesceOperation coalesce => ReadCoalescedValues(coalesce, readConstant),
            ISwitchExpressionOperation choice => choice.Arms.SelectMany(arm => ReadValueAlternatives(arm.Value, readConstant)),
            _ => [value]
        };
    }

    private static IEnumerable<IOperation> ReadConditionalValues(IConditionalOperation conditional,
        Func<IParameterSymbol, BoundConstant?>? readConstant)
    {
        if (ReadBoundConstant(conditional.Condition, readConstant) is { Value: bool selected })
        {
            return ReadValueAlternatives(selected ? conditional.WhenTrue : conditional.WhenFalse!, readConstant);
        }

        return ReadValueAlternatives(conditional.WhenTrue, readConstant).Concat(ReadValueAlternatives(conditional.WhenFalse!, readConstant));
    }

    private static IEnumerable<IOperation> ReadCoalescedValues(ICoalesceOperation coalesce,
        Func<IParameterSymbol, BoundConstant?>? readConstant)
    {
        var left = coalesce.Value;
        if (ReadBoundConstant(left, readConstant) is { } constant)
        {
            return ReadValueAlternatives(constant.Value is null ? coalesce.WhenNull : left, readConstant);
        }

        return ReadValueAlternatives(left, readConstant).Concat(ReadValueAlternatives(coalesce.WhenNull, readConstant));
    }

    private static IEnumerable<IOperation> ReadTryCastValues(IConversionOperation conversion,
        Func<IParameterSymbol, BoundConstant?>? readConstant)
    {
        return ReadTryCastConstant(conversion, readConstant) is { Value: null }
            ? [] : ReadValueAlternatives(conversion.Operand, readConstant);
    }

    private static BoundConstant? ReadBoundConstant(IOperation value, Func<IParameterSymbol, BoundConstant?>? readConstant)
    {
        value = UnwrapPreservingConversions(value);
        return value switch
        {
            IParameterReferenceOperation reference => readConstant?.Invoke(reference.Parameter),
            IConversionOperation { IsTryCast: true } conversion => ReadTryCastConstant(conversion, readConstant),
            _ => value.ConstantValue is { HasValue: true } constant ? new BoundConstant(constant.Value, value.Type) : null
        };
    }

    private static BoundConstant? ReadTryCastConstant(IConversionOperation cast, Func<IParameterSymbol, BoundConstant?>? readConstant)
    {
        var source = ReadBoundConstant(cast.Operand, readConstant);
        if (source is not { Value: not null } known)
        {
            return source;
        }

        var compilation = (CSharpCompilation)cast.SemanticModel!.Compilation;
        var conversion = compilation.ClassifyConversion(known.Type!, UnwrapNullableType(cast.Type!));
        return conversion.IsImplicit && IsTypeFilterConversion(conversion) ? source : new BoundConstant(null, cast.Type);
    }

    private static ImmutableDictionary<ISymbol, BoundConstant?> ReadArgumentConstants(ImmutableArray<IArgumentOperation> arguments,
        Func<IParameterSymbol, BoundConstant?>? readConstant = null)
    {
        return arguments.Where(argument => argument.Parameter is not null).ToImmutableDictionary(
            argument => (ISymbol)argument.Parameter!.OriginalDefinition,
            argument => ReadBoundConstant(argument.Value, readConstant), SymbolEqualityComparer.Default);
    }

    private static bool PreservesValue(IConversionOperation conversion)
    {
        return !conversion.IsTryCast && conversion.OperatorMethod is null && (conversion.Conversion.IsIdentity || conversion.Conversion.IsReference
            || SymbolEqualityComparer.Default.Equals(conversion.Operand.Type, conversion.Type)
            || conversion.SemanticModel!.ClassifyConversion((ExpressionSyntax)conversion.Operand.Syntax, conversion.Type!).IsBoxing);
    }

    private static IOperation UnwrapPreservingConversions(IOperation operation)
    {
        while (operation is IConversionOperation conversion && PreservesValue(conversion))
        {
            operation = conversion.Operand;
        }

        return operation;
    }
}
