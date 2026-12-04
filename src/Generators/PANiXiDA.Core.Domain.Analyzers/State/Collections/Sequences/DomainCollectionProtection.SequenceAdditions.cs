using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private List<IOperation>? ReadAddedElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements)
        {
            return null;
        }

        var name = invocation.TargetMethod.Name;
        if (name == nameof(Enumerable.DefaultIfEmpty))
        {
            if (elements.Count != 0)
            {
                return elements;
            }

            return invocation.Arguments.Length == 2 ? [GetArgument(invocation, 1)] : null;
        }

        return AddElements(elements, name, GetArgument(invocation, 1), element => element, ReadListElements);
    }

    private bool ExposesAddedElements(
        IInvocationOperation invocation, Func<IOperation, bool> exposesSource, Func<IOperation, bool> exposesElement)
    {
        var source = GetArgument(invocation, 0);
        var methodName = invocation.TargetMethod.Name;
        if (methodName == nameof(Enumerable.DefaultIfEmpty))
        {
            return exposesSource(source) || (invocation.Arguments.Length == 2
                && !HasKnownElements(source) && exposesElement(GetArgument(invocation, 1)));
        }

        return exposesSource(source) || (methodName == nameof(Enumerable.Concat)
            ? exposesSource(GetArgument(invocation, 1))
            : exposesElement(GetArgument(invocation, 1)));
    }

    private bool HasKnownElements(IOperation source)
    {
        if (ReadListElements(source) is { } elements)
        {
            return elements.Count != 0;
        }

        if (ReadRepeatedSequence(source) is not null)
        {
            return true;
        }

        return ResolveConditionalAccess(source) is IInvocationOperation invocation
            && types.IsEnumerableElementAddition(invocation.TargetMethod)
            && invocation.TargetMethod.Name != nameof(Enumerable.Concat);
    }

    private static bool ExposesRepeatedElements(IInvocationOperation invocation, Func<IOperation, bool> exposesElement)
    {
        return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) is not <= 0
            && exposesElement(GetArgument(invocation, 0));
    }

    private List<ProjectionInput>? ReadAddedInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var name = invocation.TargetMethod.Name;
        if (name == nameof(Enumerable.DefaultIfEmpty))
        {
            return ReadDefaultInputs(invocation, source, requireExact);
        }

        if (ReadSequenceInputs(source, requireExact) is not { } inputs)
        {
            return null;
        }

        return AddElements(inputs, name, GetArgument(invocation, 1), CreateExactProjectionInput,
            sequence => ReadSequenceInputs(sequence, requireExact));
    }

    private static List<T>? AddElements<T>(List<T> inputs, string name, IOperation following, Func<IOperation, T> createElement,
        Func<IOperation, List<T>?> readSequence)
    {
        switch (name)
        {
            case nameof(Enumerable.Append):
                inputs.Add(createElement(following));
                break;
            case nameof(Enumerable.Prepend):
                inputs.Insert(0, createElement(following));
                break;
            default:
                if (readSequence(following) is not { } appended)
                {
                    return null;
                }

                inputs.AddRange(appended);
                break;
        }

        return inputs;
    }

    private List<ProjectionInput>? ReadDefaultInputs(IInvocationOperation invocation, IOperation source, bool requireExact)
    {
        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is { Count: > 0 })
        {
            return exact;
        }

        if (!requireExact && HasKnownElements(source))
        {
            return ReadSequenceInputs(source, requireExact: false);
        }

        if (invocation.Arguments.Length != 2)
        {
            return null;
        }

        var fallback = CreateExactProjectionInput(GetArgument(invocation, 1));
        if (exact is not null)
        {
            return [fallback];
        }

        var possible = requireExact ? null : ReadSequenceInputs(source, requireExact: false);
        possible?.Add(fallback);
        return possible;
    }
}
