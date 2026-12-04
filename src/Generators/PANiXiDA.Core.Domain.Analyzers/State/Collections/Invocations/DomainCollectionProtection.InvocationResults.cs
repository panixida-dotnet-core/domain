using System.Runtime.CompilerServices;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

using TaskResult = (PANiXiDA.Core.Domain.Analyzers.State.Collections.DomainCollectionProtection Analysis, Microsoft.CodeAnalysis.IOperation? Value);

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    internal bool ExposesForwardedOutputValue(IInvocationOperation invocation, IOperation value)
    {
        var inputs = invocation.Arguments.Where(argument => argument.Parameter?.RefKind == RefKind.None)
            .Select(argument => new KeyValuePair<ISymbol, ProjectionInput>(argument.Parameter!.OriginalDefinition, CreateExactProjectionInput(argument.Value)));
        var analysis = new DomainCollectionProtection(types, projectedInputs.SetItems(inputs), activeIndexedAssignments);
        return analysis.ExposesUnprotectedCollection(value);
    }

    private IOperation? GetKnownTaskResult(IOperation operation)
    {
        var results = ReadTaskResults(operation);
        return results.Length == 1 ? results[0].Value : null;
    }

    private TaskResult[] ReadTaskResults(IOperation operation, bool followChoices = false,
        Dictionary<(DomainCollectionProtection Analysis, IOperation Operation), TaskResult[]>? choices = null)
    {
        operation = ResolveCollectionValue(ResolveProjectionSource(operation));
        if (GetForwardedTask(operation) is { } receiver)
        {
            return ReadTaskResults(receiver, followChoices: true, choices);
        }

        if (followChoices && operation is IConditionalOperation or ICoalesceOperation or ISwitchExpressionOperation
            or IPropertyReferenceOperation or IFieldReferenceOperation { Field.CorrespondingTupleField: not null })
        {
            return ReadTaskChoiceResults(operation, choices ?? []);
        }

        return operation switch
        {
            IInvocationOperation { Arguments.Length: 1 } invocation when types.IsTaskResultFactory(invocation.TargetMethod)
                => [(this, invocation.Arguments[0].Value)],
            IObjectCreationOperation { Constructor: { } constructor, Arguments.Length: 1 } creation
                when types.IsValueTaskResultConstructor(constructor) => [(this, creation.Arguments[0].Value)],
            _ => []
        };
    }

    private TaskResult[] ReadTaskChoiceResults(IOperation operation,
        Dictionary<(DomainCollectionProtection Analysis, IOperation Operation), TaskResult[]> choices)
    {
        var key = (this, operation);
        if (!choices.TryGetValue(key, out var results))
        {
            results = [.. ReadTaskReceivers(operation).SelectMany(ReadResults).Distinct()];
            choices.Add(key, results);
        }

        return results;

        IEnumerable<TaskResult> ReadResults(TaskResult receiver) => receiver.Value is { } value
            ? receiver.Analysis.ReadTaskResults(value, followChoices: true, choices).DefaultIfEmpty((receiver.Analysis, null))
            : [receiver];
    }

    private IEnumerable<TaskResult> ReadTaskReceivers(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation property => ReadKnownPropertyValues(property).Select(value => (this, value)),
            IFieldReferenceOperation field => ReadTupleFieldValues(field),
            _ => ReadValueAlternatives(operation, ReadProjectionConstant).Select(value => (this, (IOperation?)value))
        };
    }

    private IOperation? GetForwardedTask(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation property when property.Property.Name == nameof(Task<>.Result) && types.IsTaskType(property.Property.ContainingType)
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

        if (method.Name == nameof(TaskAwaiter.GetResult)
            && invocation.Instance is { } instance
            && ResolveCollectionValue(instance) is IInvocationOperation { TargetMethod.Name: nameof(Task.GetAwaiter), Instance: { } receiver } awaiter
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
            || ResolveCollectionValue(awaiter.Instance!) is IInvocationOperation { TargetMethod.Name: nameof(Task.ConfigureAwait) } configured
                && types.IsTaskType(configured.TargetMethod.ContainingType);
    }

    private bool ExposesInvocation(IInvocationOperation invocation) =>
        ExposesKnownInvocation(invocation) ?? ExposesOpaqueInvocation(invocation);

    private bool? ExposesKnownInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (IsArrayGetValue(method))
        {
            return ExposesArrayGetValue(invocation);
        }

        if (IsArrayClone(method))
        {
            return true;
        }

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
        return method.Name is nameof(Task.ConfigureAwait) or nameof(ValueTask<>.AsTask) && types.IsTaskType(method.ContainingType);
    }
}
