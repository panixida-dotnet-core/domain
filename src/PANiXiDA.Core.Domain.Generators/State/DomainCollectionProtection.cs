using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Generators.State;

internal sealed class DomainCollectionProtection(DomainStateTypes types)
{
    internal bool ExposesUnprotectedCollection(IOperation? operation)
    {
        if (operation is null or IThrowOperation
            || operation.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        return operation switch
        {
            IConversionOperation conversion => ExposesThroughConversion(conversion),
            IParenthesizedOperation parenthesized => ExposesUnprotectedCollection(parenthesized.Operand),
            IConditionalOperation conditional => ExposesUnprotectedCollection(conditional.WhenTrue)
                || ExposesUnprotectedCollection(conditional.WhenFalse),
            ICoalesceOperation coalesce => ExposesUnprotectedCollection(coalesce.Value)
                || ExposesUnprotectedCollection(coalesce.WhenNull),
            ISwitchExpressionOperation switchExpression => switchExpression.Arms.Any(arm =>
                ExposesUnprotectedCollection(arm.Value)),
            ITupleOperation tuple => tuple.Elements.Any(ExposesUnprotectedCollection),
            IInvocationOperation invocation => HasUnprotectedType(invocation.Type)
                || ExposesErasedPayload(invocation.Type, invocation.Arguments),
            IObjectCreationOperation creation => HasUnprotectedType(creation.Type)
                || ExposesErasedPayload(creation.Type, creation.Arguments)
                || creation.Type is { } type && HasErasedType(type) && ExposesInitializer(creation.Initializer),
            ICollectionExpressionOperation collection => HasUnprotectedType(collection.Type)
                || collection.Elements.Any(ExposesElement),
            _ => HasUnprotectedType(operation.Type)
        };
    }

    private bool ExposesThroughConversion(IConversionOperation conversion)
    {
        if (conversion.Type is { } target && types.IsReadOnlyView(target)
            && (conversion.OperatorMethod is null || types.IsMemoryView(conversion.OperatorMethod.ContainingType)))
        {
            return types.ContainsUnprotectedCollection(target)
                || HasErasedType(target) && ExposesCollectionElements(conversion.Operand);
        }

        if (conversion.OperatorMethod is not null)
        {
            return (conversion.Type is { } convertedType && types.ContainsCollection(convertedType))
                || (conversion.Operand.Type is { } operandType && types.ContainsCollection(operandType))
                || ExposesUnprotectedCollection(conversion.Operand);
        }

        return ExposesUnprotectedCollection(conversion.Operand);
    }

    private bool ExposesErasedPayload(ITypeSymbol? resultType, ImmutableArray<IArgumentOperation> arguments)
    {
        if (resultType is null || !DomainStateTypes.GetTypeArguments(resultType).Any(HasErasedType))
        {
            return false;
        }

        return arguments.Any(argument => argument.Parameter?.Type is { } parameterType && HasErasedType(parameterType)
            && (types.IsCollection(parameterType)
                ? ExposesCollectionElements(argument.Value)
                : ExposesUnprotectedCollection(argument.Value)));
    }

    private bool ExposesCollectionElements(IOperation operation)
    {
        if (operation.Type is { } type && types.GetCollectionElements(type).Any(types.ContainsUnprotectedCollection))
        {
            return true;
        }

        return operation switch
        {
            IConversionOperation { OperatorMethod: null } conversion => ExposesCollectionElements(conversion.Operand),
            ICollectionExpressionOperation collection => collection.Elements.Any(ExposesElement),
            IArrayCreationOperation { Initializer: { } initializer } =>
                initializer.ElementValues.Any(ExposesUnprotectedCollection),
            IObjectCreationOperation creation => ExposesInitializer(creation.Initializer),
            _ => false
        };
    }

    private bool ExposesElement(IOperation element)
    {
        return element is ISpreadOperation spread
            ? ExposesCollectionElements(spread.Operand)
            : ExposesUnprotectedCollection(element);
    }

    private bool ExposesInitializer(IObjectOrCollectionInitializerOperation? initializer)
    {
        return initializer?.Initializers.Any(operation => operation switch
        {
            ISimpleAssignmentOperation assignment => ExposesUnprotectedCollection(assignment.Value),
            IInvocationOperation invocation => invocation.Arguments.Any(item => ExposesUnprotectedCollection(item.Value)),
            _ => false
        }) == true;
    }

    private bool HasUnprotectedType(ITypeSymbol? type)
    {
        return type is not null && types.ContainsUnprotectedCollection(type);
    }

    private static bool HasErasedType(ITypeSymbol type)
    {
        return type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Dynamic
            || DomainStateTypes.GetTypeArguments(type).Any(HasErasedType);
    }
}
