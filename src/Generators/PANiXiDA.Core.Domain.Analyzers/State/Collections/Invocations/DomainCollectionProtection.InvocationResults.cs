using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private IOperation? GetKnownTaskResult(IOperation operation)
    {
        var results = ReadTaskResults(operation);
        return results.Length == 1 ? results[0] : null;
    }

    private IOperation?[] ReadTaskResults(IOperation operation, bool followChoices = false,
        Dictionary<IOperation, IOperation?[]>? choices = null)
    {
        operation = ResolveCollectionValue(operation);
        if (GetForwardedTask(operation) is { } receiver)
        {
            return ReadTaskResults(receiver, followChoices: true, choices);
        }

        if (followChoices && operation is IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation or IPropertyReferenceOperation)
        {
            return ReadTaskChoiceResults(operation, choices ?? []);
        }

        return operation switch
        {
            IInvocationOperation { Arguments.Length: 1 } invocation when types.IsTaskResultFactory(invocation.TargetMethod)
                => [invocation.Arguments[0].Value],
            IObjectCreationOperation { Constructor: { } constructor, Arguments.Length: 1 } creation
                when types.IsValueTaskResultConstructor(constructor) => [creation.Arguments[0].Value],
            _ => []
        };
    }

    private IOperation?[] ReadTaskChoiceResults(IOperation operation, Dictionary<IOperation, IOperation?[]> choices)
    {
        if (!choices.TryGetValue(operation, out var results))
        {
            var alternatives = operation is IPropertyReferenceOperation property
                ? ReadKnownPropertyValues(property) : ReadValueAlternatives(operation, ReadProjectionConstant);
            results = [.. alternatives.SelectMany(value => value is null ? [null]
                : ReadTaskResults(value, followChoices: true, choices).DefaultIfEmpty()).Distinct()];
            choices.Add(operation, results);
        }

        return results;
    }

    private IOperation? GetForwardedTask(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation property when property.Property.Name == "Result" && types.IsTaskType(property.Property.ContainingType)
                => property.Instance,
            IAwaitOperation awaited => awaited.Operation,
            IInvocationOperation invocation => GetForwardedInvocationTask(invocation),
            IObjectCreationOperation { Arguments.Length: 1 } creation
                when creation.Arguments[0].Parameter is { } parameter && types.IsValueTaskWrappingParameter(parameter)
                => creation.Arguments[0].Value,
            _ => null
        };
    }

    private IOperation? GetForwardedInvocationTask(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (IsTaskForwarder(method))
        {
            return invocation.Instance;
        }

        if (method.Name == "GetResult"
            && invocation.Instance is { } instance
            && ResolveCollectionValue(instance) is IInvocationOperation { TargetMethod.Name: "GetAwaiter", Instance: { } receiver } awaiter
            && IsTaskAwaiter(awaiter)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, awaiter.TargetMethod.ReturnType))
        {
            return receiver;
        }

        return null;
    }

    private bool IsTaskAwaiter(IInvocationOperation awaiter)
    {
        return types.IsTaskType(awaiter.TargetMethod.ContainingType)
            || ResolveCollectionValue(awaiter.Instance!) is IInvocationOperation { TargetMethod.Name: "ConfigureAwait" } configured
                && types.IsTaskType(configured.TargetMethod.ContainingType);
    }

    private bool ExposesInvocation(IInvocationOperation invocation) =>
        ExposesKnownInvocation(invocation) ?? ExposesOpaqueInvocation(invocation);

    private bool? ExposesKnownInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name == nameof(Enumerable.AsEnumerable) && types.IsEnumerableElementPreserving(method))
        {
            return ExposesUnprotectedCollection(GetArgument(invocation, 0));
        }

        if (types.IsReferenceTupleFactory(method) || types.IsKeyValuePairFactory(method))
        {
            return invocation.Arguments.Any(argument => ExposesUnprotectedCollection(argument.Value));
        }

        if (ExposesBuilderResult(invocation) is bool builderExposes)
        {
            return builderExposes;
        }

        if (types.IsEnumerableElementOperator(method))
        {
            return ExposesEnumerableElement(invocation);
        }

        if (IsMemorySlice(method))
        {
            return types.ContainsMutableCollection(method.ReturnType) || ExposesSliceElements(invocation);
        }

        if (IsReadOnlyWrapperFactory(method))
        {
            return types.ContainsMutableCollection(method.ReturnType)
                || (invocation.Instance is { } receiver
                    ? ExposesCopiedElements(receiver)
                    : invocation.Arguments.Any(ExposesCollectionArgument));
        }

        if (types.IsImmutableCollectionCopy(method))
        {
            return types.ContainsMutableCollection(method.ReturnType) || invocation.Arguments.Any(ExposesCollectionArgument);
        }

        if (types.IsDictionaryProjection(method))
        {
            return ExposesDictionaryProjection(invocation);
        }

        return ExposesListSearch(invocation) ?? ExposesImmutableInvocation(invocation);
    }

    private bool ExposesOpaqueInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (HasUnprotectedType(method.ReturnType))
        {
            return !types.IsImmutableElementFactory(method) || types.ContainsMutableCollection(method.ReturnType)
                || invocation.Arguments.Any(ExposesCollectionArgument);
        }

        return ExposesErasedPayload(method.ReturnType, invocation.Arguments)
            || (IsTaskForwarder(method) && ExposesUnprotectedCollection(invocation.Instance!));
    }

    private bool IsTaskForwarder(IMethodSymbol method)
    {
        return method.Name is "ConfigureAwait" or "AsTask" && types.IsTaskType(method.ContainingType);
    }
}
