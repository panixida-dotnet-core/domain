using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private IOperation? GetKnownTaskResult(IOperation operation)
    {
        return ResolveCollectionValue(operation) switch
        {
            IInvocationOperation invocation => GetKnownInvocationTaskResult(invocation),
            IObjectCreationOperation { Constructor: { } constructor, Arguments.Length: 1 } creation
                when types.IsValueTaskResultConstructor(constructor) => creation.Arguments[0].Value,
            IPropertyReferenceOperation property when property.Property.Name == "Result" && types.IsTaskType(property.Property.ContainingType)
                => GetKnownTaskResult(property.Instance!),
            IAwaitOperation awaited => GetKnownTaskResult(awaited.Operation),
            _ => null
        };
    }

    private IOperation? GetKnownInvocationTaskResult(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (invocation.Arguments.Length == 1 && types.IsTaskResultFactory(method))
        {
            return invocation.Arguments[0].Value;
        }

        if (IsTaskForwarder(method))
        {
            return GetKnownTaskResult(invocation.Instance!);
        }

        if (method.Name == "GetResult"
            && invocation.Instance is { } instance
            && ResolveCollectionValue(instance) is IInvocationOperation { TargetMethod.Name: "GetAwaiter", Instance: { } receiver } awaiter
            && IsTaskAwaiter(awaiter)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, awaiter.TargetMethod.ReturnType))
        {
            return GetKnownTaskResult(receiver);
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
