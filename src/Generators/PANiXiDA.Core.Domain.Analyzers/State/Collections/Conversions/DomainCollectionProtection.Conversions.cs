using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    internal bool ExposesUnprotectedProjection(ITypeSymbol source, ITypeSymbol target, IMethodSymbol? operatorMethod)
    {
        if (IsScalar(UnwrapNullableType(target)))
        {
            return false;
        }

        if (IsStandardReadOnlyConversion(target, operatorMethod))
        {
            return types.ContainsUnprotectedCollection(target);
        }

        return operatorMethod is null
            ? types.ContainsUnprotectedCollection(source)
            : types.ContainsCollection(target) || types.ContainsCollection(source);
    }

    private bool ExposesThroughConversion(IConversionOperation conversion)
    {
        var target = conversion.Type!;
        return (!conversion.Conversion.IsImplicit && conversion.OperatorMethod is null && types.ContainsMutableCollection(target))
            || ExposesConvertedValue(conversion.Operand, target, conversion.OperatorMethod);
    }

    internal bool ExposesConvertedValue(IOperation operand, ITypeSymbol target, IMethodSymbol? operatorMethod)
    {
        if (IsScalar(UnwrapNullableType(target)))
        {
            return false;
        }

        if (IsStandardReadOnlyConversion(target, operatorMethod))
        {
            return types.ContainsMutableCollection(target) || ExposesCopiedElements(operand);
        }

        if (operatorMethod is not null)
        {
            return types.ContainsCollection(target)
                || (operand.Type is { } operandType && types.ContainsCollection(operandType))
                || ExposesUnprotectedCollection(operand);
        }

        return ExposesUnprotectedCollection(operand);
    }

    private bool IsStandardReadOnlyConversion(ITypeSymbol target, IMethodSymbol? operatorMethod)
    {
        return types.IsReadOnlyView(target)
            && (operatorMethod is null || types.IsMemoryView(operatorMethod.ContainingType));
    }

    private bool PreservesCollectionElements(IConversionOperation conversion)
    {
        return conversion.OperatorMethod is null || IsStandardReadOnlyConversion(conversion.Type!, conversion.OperatorMethod);
    }

    private bool ExposesErasedPayload(ITypeSymbol resultType, ImmutableArray<IArgumentOperation> arguments)
    {
        if (!DomainStateTypes.GetTypeArguments(resultType).Any(types.HasErasedType))
        {
            return false;
        }

        return arguments.Any(ExposesErasedArgument);
    }

    private bool ExposesErasedArgument(IArgumentOperation argument)
    {
        return argument.Parameter is { Type: var parameterType } && types.HasErasedType(parameterType)
            && (types.IsCollection(parameterType)
                ? ExposesCollectionElements(argument.Value)
                : ExposesUnprotectedCollection(argument.Value));
    }

    private bool ExposesCollectionElements(IOperation operation)
    {
        operation = ResolveConditionalAccess(operation);
        if (types.GetCollectionElements(operation.Type).Any(types.ContainsUnprotectedCollection))
        {
            return true;
        }

        return operation switch
        {
            ILocalReferenceOperation local => ExposesLocalCollectionElements(local),
            IConversionOperation conversion when PreservesCollectionElements(conversion) => ExposesCollectionElements(conversion.Operand),
            IConditionalOperation conditional => ExposesCollectionElements(conditional.WhenTrue)
                || ExposesCollectionElements(conditional.WhenFalse!),
            ICoalesceOperation coalesce => ExposesCollectionElements(coalesce.Value)
                || ExposesCollectionElements(coalesce.WhenNull),
            ISwitchExpressionOperation switchExpression => switchExpression.Arms.Any(arm => ExposesCollectionElements(arm.Value)),
            ICollectionExpressionOperation collection => collection.Elements.Any(ExposesElement),
            IArrayCreationOperation { Initializer: { } initializer } =>
                ReadArrayElements(initializer).Any(ExposesUnprotectedCollection),
            IInvocationOperation invocation => ExposesInvocationElements(invocation),
            IPropertyReferenceOperation property => ExposesPropertyElements(property) ?? false,
            IObjectCreationOperation creation => ExposesInitializer(creation.Initializer)
                || types.RetainsConstructorElements(creation.Type!) && creation.Arguments
                    .Any(argument => types.IsCollection(argument.Parameter!.Type) && ExposesCollectionElements(argument.Value)),
            _ => false
        };
    }

    private bool ExposesLocalCollectionElements(ILocalReferenceOperation local)
    {
        var (source, unknownContents) = ResolveCopiedElementsLocal(local);
        return unknownContents || source != local && ExposesCopiedElements(source);
    }

    private static IOperation ResolveConditionalAccess(IOperation operation)
    {
        return operation switch
        {
            IConditionalAccessOperation access => ResolveConditionalAccess(access.WhenNotNull),
            IConditionalAccessInstanceOperation instance => ResolveConditionalAccess(GetConditionalReceiver(instance)),
            _ => operation
        };
    }

    private static IOperation GetConditionalReceiver(IOperation child)
    {
        var parent = child.Parent!;
        return parent is IConditionalAccessOperation access && ReferenceEquals(access.WhenNotNull, child)
            ? access.Operation
            : GetConditionalReceiver(parent);
    }
}
