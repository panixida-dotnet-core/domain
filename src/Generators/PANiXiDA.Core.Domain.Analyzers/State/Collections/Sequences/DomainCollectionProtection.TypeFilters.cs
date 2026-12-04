using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private bool ExposesTypeFilteredSource(IOperation source, ITypeSymbol resultType)
    {
        source = ResolveProjectionSource(source);
        if (ReadListElements(source) is { } candidates)
        {
            return candidates.Any(element => ExposesTypeFilteredElement(element, resultType));
        }

        if (source is IPropertyReferenceOperation property && ReadDictionaryView(property) is { } values)
        {
            return values.Any(element => ExposesTypeFilteredElement(element, resultType));
        }

        return source switch
        {
            IPropertyReferenceOperation view when (ExposesKnownPropertyElements(view, resultType)
                ?? ExposesProjectedDictionaryView(view, resultType)) is bool exposes => exposes,
            IFieldReferenceOperation { Field.CorrespondingTupleField: not null } field => ExposesTupleFieldElements(field, resultType),
            IParameterReferenceOperation parameter when ReadPossibleProjectionSource(parameter) is { } possible =>
                ExposesTypeFilteredSource(possible, resultType) || types.GetCollectionElements(parameter.Type)
                    .Any(element => ExposesOpaqueProjection(parameter, element, resultType)),
            IConversionOperation { OperatorMethod: null } conversion => ExposesTypeFilteredSource(conversion.Operand, resultType),
            IConditionalOperation conditional => ExposesTypeFilteredSource(conditional.WhenTrue, resultType)
                || ExposesTypeFilteredSource(conditional.WhenFalse!, resultType),
            ICoalesceOperation coalesce => ExposesTypeFilteredSource(coalesce.Value, resultType)
                || ExposesTypeFilteredSource(coalesce.WhenNull, resultType),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => ExposesTypeFilteredSource(arm.Value, resultType)),
            ICollectionExpressionOperation literal => literal.Elements.Any(element => element is ISpreadOperation spread
                ? ExposesTypeFilteredSource(spread.Operand, resultType)
                : ExposesTypeFilteredElement(element, resultType)),
            IInvocationOperation invocation => ExposesTypeFilteredInvocation(invocation, resultType),
            _ => ExposesUnknownTypeFilteredSource(source, resultType)
        };
    }

    private bool ExposesTypeFilteredInvocation(IInvocationOperation invocation, ITypeSymbol resultType)
    {
        var method = invocation.TargetMethod;
        if (IsListFindAll(method))
        {
            return ExposesListFindAll(invocation, resultType);
        }

        if (types.IsEnumerableRepeat(method))
        {
            return ExposesRepeatedElements(invocation, element => ExposesTypeFilteredElement(element, resultType));
        }

        if (types.IsEnumerableProjection(method))
        {
            return ExposesProjectedElements(invocation, resultType);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ExposesAddedElements(invocation,
                source => ExposesTypeFilteredSource(source, resultType),
                element => ExposesTypeFilteredElement(element, resultType));
        }

        if (IsCollectionCopy(method))
        {
            return ExposesTypeFilteredSource(GetCollectionCopySource(invocation), resultType);
        }

        if (types.IsEnumerableWhere(method) || types.IsEnumerableElementPreserving(method)
            || (types.IsEnumerableSelection(method) && method.Name != nameof(Enumerable.OfType)))
        {
            return ExposesTypeFilteredSource(GetArgument(invocation, 0), resultType);
        }

        return ExposesUnknownTypeFilteredSource(invocation, resultType);
    }

    private bool ExposesTypeFilteredElement(IOperation element, ITypeSymbol resultType)
    {
        element = ResolveSelectorLocal(UnwrapPreservingConversions(ResolveConditionalAccess(element)));
        return element switch
        {
            ISimpleAssignmentOperation assignment => ExposesTypeFilteredElement(assignment.Value, resultType),
            ICoalesceAssignmentOperation coalescing => ExposesCoalescingAssignment(coalescing, resultType),
            _ => ExposesTypeFilteredValue(element, resultType)
        };
    }

    private bool ExposesTypeFilteredValue(IOperation element, ITypeSymbol resultType)
    {
        if (ExposesSelectorTuple(element, resultType) is { } exposesTuple)
        {
            return exposesTuple;
        }

        if (element is IParameterReferenceOperation parameter && projectedInputs.TryGetValue(parameter.Parameter, out var input))
        {
            return input.ExposesCollection(resultType) || (!input.IsExact && HasUnprotectedType(parameter.Type)
                && ReadTypeFilterMatch(parameter, resultType) != false);
        }

        if (element is IArrayElementReferenceOperation access)
        {
            return ExposesArrayElement(access, resultType);
        }

        if (element is IInvocationOperation invocation)
        {
            if (IsArrayGetValue(invocation.TargetMethod))
            {
                return ExposesArrayGetValue(invocation, resultType);
            }

            if (IsArrayClone(invocation.TargetMethod))
            {
                return ReadTypeFilterMatch(invocation.Instance!, resultType) != false;
            }
        }

        if (element is IPropertyReferenceOperation list && IsListIndexer(list.Property))
        {
            return ExposesPositionalElement(list, resultType);
        }

        if (ExposesTypeFilteredMember(element, resultType) is bool exposesKnownMember)
        {
            return exposesKnownMember;
        }

        if (element is IPropertyReferenceOperation member && ExposesIndexedPairMember(member, resultType) is bool exposesMember)
        {
            return exposesMember;
        }

        return ExposesUnprotectedCollection(element) && ReadTypeFilterMatch(element, resultType) != false;
    }

    private bool? ExposesTypeFilteredMember(IOperation element, ITypeSymbol resultType)
    {
        IEnumerable<IOperation?> resolved = element switch
        {
            IPropertyReferenceOperation property => ReadKnownPropertyValues(property),
            IFieldReferenceOperation field when ReadTupleElement(field) is { } value => [value],
            _ => []
        };
        var matches = resolved.Where(value => value is null || SymbolEqualityComparer.Default.Equals(element.Type, value.Type)).ToArray();
        return matches.All(value => value is null) ? null : matches.Any(value => value is null
            ? HasUnprotectedType(element.Type) && ReadTypeFilterMatch(element, resultType) != false
            : ExposesTypeFilteredElement(value, resultType));
    }

    private bool ExposesCoalescingAssignment(ICoalesceAssignmentOperation assignment, ITypeSymbol? filterType)
    {
        return Exposes(assignment.Target) || (CanStoreCoalescingValue(assignment) && Exposes(assignment.Value));

        bool Exposes(IOperation value) => filterType is null
            ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType);
    }

    private bool CanStoreCoalescingValue(ICoalesceAssignmentOperation assignment)
    {
        if (ReadIndexedAccess(assignment.Target) is not { } target
            || ResolveIndexedReceiver(target.Receiver) is not IParameterReferenceOperation receiver
            || FindEnclosingSelector(assignment) is not { } selector)
        {
            return true;
        }

        var writes = selector.Body.Descendants().OfType<IAssignmentOperation>()
            .Where(write => FindEnclosingSelector(write) == selector && MatchIndexedWrite(target.Indices, receiver, write) != false);
        return !HasNonNullIndexedCell(receiver.Parameter, target.Indices, selector, writes);
    }

    private bool ExposesUnknownTypeFilteredSource(IOperation source, ITypeSymbol resultType) =>
        CanContainFilteredCollection(resultType) && ExposesCopiedElements(source);

    private bool CanContainFilteredCollection(ITypeSymbol resultType)
    {
        resultType = UnwrapNullableType(resultType);
        return !IsScalar(resultType) && (!resultType.IsUnmanagedType || types.ContainsCollection(resultType));
    }

    private static bool IsScalar(ITypeSymbol type)
    {
        return type.TypeKind == TypeKind.Enum || type.SpecialType == SpecialType.System_String
            || (type.IsValueType && type.SpecialType != SpecialType.None);
    }

    private List<IOperation>? ReadTypeFilteredElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } candidates)
        {
            return null;
        }

        var resultType = UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]);
        return FilterInputs(candidates, requireExact: true, element => ReadTypeFilterMatch(element, resultType));
    }

    private static bool? ReadTypeFilterMatch(IOperation element, ITypeSymbol resultType)
    {
        element = UnwrapPreservingConversions(element);
        var model = element.SemanticModel!;
        if (element.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        var compilation = (CSharpCompilation)model.Compilation;
        var conversionToResult = compilation.ClassifyConversion(UnwrapNullableType(element.Type!), resultType);
        if (!IsTypeFilterConversion(conversionToResult))
        {
            return false;
        }

        return conversionToResult.IsImplicit && model.GetTypeInfo((ExpressionSyntax)element.Syntax).Nullability.FlowState == NullableFlowState.NotNull
            ? true
            : null;
    }

    private static bool IsTypeFilterConversion(Conversion conversion)
    {
        return conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsUnboxing;
    }

    private static ITypeSymbol UnwrapNullableType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;
    }

    private static bool? ReadConstantPredicate(IOperation predicate)
    {
        return ReadConstantSelector(predicate).Value as bool?;
    }

    private static Optional<object?> ReadConstantSelector(IOperation selector)
    {
        if (selector is not IDelegateCreationOperation
            {
                Target: IAnonymousFunctionOperation { Body.Operations.Length: 1 } function
            })
        {
            return default;
        }

        return function.Body.Operations.OfType<IReturnOperation>()
            .SelectMany(returned => returned.ChildOperations)
            .Select(value => value.ConstantValue)
            .FirstOrDefault();
    }
}
