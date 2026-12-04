using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool HasUntrackedIndexedReceiverUse(IParameterSymbol receiver, IAnonymousFunctionOperation selector, IOperation? sequenceRead = null)
    {
        return selector.Body.Descendants().Where(reference => reference is IParameterReferenceOperation or ILocalReferenceOperation)
            .Any(reference => ResolveIndexedReceiver(reference, selector) is IParameterReferenceOperation resolved
                && SymbolEqualityComparer.Default.Equals(resolved.Parameter, receiver) && !IsTrackedIndexedReceiverUse(reference, selector, sequenceRead))
            || selector.Syntax.DescendantNodes().Any(node => node is RefExpressionSyntax or ArgumentSyntax { RefKindKeyword.RawKind: not 0 });
    }

    private bool IsTrackedIndexedReceiverUse(IOperation reference, IAnonymousFunctionOperation selector, IOperation? sequenceRead)
    {
        if (reference == sequenceRead)
        {
            return true;
        }

        if (FindEnclosingSelector(reference) != selector)
        {
            return false;
        }

        IOperation value = reference;
        while (value.Parent is IConversionOperation conversion && PreservesValue(conversion))
        {
            value = conversion;
        }

        var use = value.Parent!;
        if (ReadIndexedAccess(use)?.Receiver == value)
        {
            return sequenceRead is null || !IsUnsupportedIndexedWrite(use);
        }

        return use is IReturnOperation
            || IsIndexedReceiverMemberRead(use)
            || (sequenceRead is not null && IsDictionarySequenceArgument(use))
            || (use is IVariableInitializerOperation initializer
                && IsStableIndexedAlias(((IVariableDeclaratorOperation)initializer.Parent!).Symbol, selector.Body));
    }

    private bool IsDictionarySequenceArgument(IOperation operation)
    {
        return operation is IArgumentOperation { Parent: IInvocationOperation { TargetMethod.Name: RemoveRange or AddRange or SetItems } invocation }
            && types.IsImmutableCollectionType(invocation.TargetMethod.ContainingType)
            && invocation.TargetMethod.ContainingType.Arity == 2;
    }

    private bool IsIndexedReceiverMemberRead(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation property when property.Property.ContainingType.SpecialType == SpecialType.System_Array =>
                property.Property.Name is nameof(Array.Length) or nameof(Array.LongLength) or nameof(Array.Rank),
            IPropertyReferenceOperation property => property.Property.Name == nameof(List<>.Count)
                && types.IsListType(property.Property.ContainingType),
            IInvocationOperation { TargetMethod.ContainingType.SpecialType: SpecialType.System_Array } invocation =>
                invocation.TargetMethod.Name is nameof(Array.GetLength) or nameof(Array.GetLongLength)
                    or nameof(Array.GetLowerBound) or nameof(Array.GetUpperBound) or nameof(Array.GetValue),
            _ => false
        };
    }
}
