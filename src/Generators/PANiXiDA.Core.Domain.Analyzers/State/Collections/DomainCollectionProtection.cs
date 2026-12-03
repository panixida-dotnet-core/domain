using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection(DomainStateTypes types)
{
    private const string Reverse = nameof(Enumerable.Reverse);
    private const string AddRange = nameof(ImmutableDictionary<,>.AddRange);
    private const string SetItem = nameof(ImmutableList<>.SetItem);
    private const string SetItems = nameof(ImmutableDictionary<,>.SetItems);
    private const string Replace = nameof(ImmutableList<>.Replace);
    private const string Remove = nameof(ImmutableList<>.Remove);
    private const string RemoveRange = nameof(ImmutableList<>.RemoveRange);
    private const string GetRange = nameof(ImmutableList<>.GetRange);
    private const string Slice = nameof(ReadOnlySpan<>.Slice);
    private const string TupleRest = nameof(ValueTuple<,,,,,,,>.Rest);
    private const int TupleRestOrdinal = 7;

    private static readonly ImmutableHashSet<ISymbol> NoReplacedMembers = ImmutableHashSet.Create<ISymbol>(SymbolEqualityComparer.Default);
    private static readonly ImmutableDictionary<ISymbol, ProjectionInput> NoProjectionInputs =
        ImmutableDictionary.Create<ISymbol, ProjectionInput>(SymbolEqualityComparer.Default);
    private static readonly HashSet<BoundConstant> NoExcludedDictionaryKeys = [];
    private static readonly ImmutableArray<string> ReferenceTupleMemberNames =
    [
        nameof(Tuple<>.Item1), nameof(Tuple<,>.Item2), nameof(Tuple<,,>.Item3), nameof(Tuple<,,,>.Item4),
        nameof(Tuple<,,,,>.Item5), nameof(Tuple<,,,,,>.Item6), nameof(Tuple<,,,,,,>.Item7), TupleRest
    ];

    private static readonly HashSet<string> ImmutableMethodsRetainingElements = new(StringComparer.Ordinal)
    {
        nameof(ImmutableList<>.Add), AddRange, nameof(ImmutableList<>.Insert), nameof(ImmutableList<>.InsertRange),
        nameof(ImmutableQueue<>.Enqueue), nameof(ImmutableStack<>.Push), nameof(ImmutableHashSet<>.Union), nameof(ImmutableList<>.Sort), Reverse,
        nameof(ImmutableHashSet<>.WithComparer), nameof(ImmutableDictionary<,>.WithComparers)
    };

    private static readonly HashSet<string> ImmutableRemovingMethods = new(StringComparer.Ordinal)
    {
        Remove, nameof(ImmutableList<>.RemoveAll), nameof(ImmutableList<>.RemoveAt), RemoveRange, "RemoveWhere",
        nameof(ImmutableHashSet<>.Except), nameof(ImmutableHashSet<>.Intersect), nameof(ImmutableQueue<>.Dequeue), nameof(ImmutableStack<>.Pop)
    };

    private static readonly HashSet<string> IndexedImmutableUpdates = new(StringComparer.Ordinal)
    {
        nameof(ImmutableList<>.Add), nameof(ImmutableStack<>.Push), nameof(ImmutableQueue<>.Enqueue),
        nameof(ImmutableStack<>.Pop), nameof(ImmutableQueue<>.Dequeue), SetItem, Replace, GetRange, Slice
    };

    private readonly ImmutableDictionary<ISymbol, ProjectionInput> projectedInputs = NoProjectionInputs;
    private readonly ImmutableHashSet<IOperation> activeIndexedAssignments = [];
    private readonly Dictionary<(IOperation Operation, bool ElementsOnly), bool>? exposureResults;

    private DomainCollectionProtection(DomainStateTypes types, ImmutableDictionary<ISymbol, ProjectionInput> projectedInputs,
        ImmutableHashSet<IOperation> activeIndexedAssignments, Dictionary<(IOperation Operation, bool ElementsOnly), bool>? exposureResults = null)
        : this(types)
    {
        this.projectedInputs = projectedInputs;
        this.activeIndexedAssignments = activeIndexedAssignments;
        this.exposureResults = exposureResults;
    }

    private DomainCollectionProtection WithExposureResults() => exposureResults is null
        ? new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments, []) : this;

    private bool ReadExposure(IOperation operation, bool elementsOnly, Func<IOperation, bool> analyze)
    {
        var key = (operation, elementsOnly);
        if (!exposureResults!.TryGetValue(key, out var exposes))
        {
            exposes = analyze(operation);
            exposureResults[key] = exposes;
        }

        return exposes;
    }

    internal bool ExposesUnprotectedCollection(IOperation operation)
    {
        operation = ResolveCollectionValue(operation);
        var analysis = WithExposureResults();
        return analysis.ReadExposure(operation, elementsOnly: false, analysis.CheckCollectionExposure);
    }

    private bool CheckCollectionExposure(IOperation operation)
    {
        if (operation.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        var taskResults = ReadTaskResults(operation);
        if (taskResults.Length > 0)
        {
            return taskResults.Any(result => result.Value is { } value
                ? result.Analysis.ExposesUnprotectedCollection(value) : HasUnprotectedType(operation.Type));
        }

        if (IsKnownEmpty(operation))
        {
            return types.ContainsMutableCollection(operation.Type!);
        }

        return operation switch
        {
            IConversionOperation conversion => ExposesThroughConversion(conversion),
            ISimpleAssignmentOperation assignment => ExposesUnprotectedCollection(assignment.Value),
            ICoalesceAssignmentOperation assignment => ExposesCoalescingAssignment(assignment, filterType: null),
            IConditionalOperation conditional => ExposesUnprotectedCollection(conditional.WhenTrue)
                || ExposesUnprotectedCollection(conditional.WhenFalse!),
            ICoalesceOperation coalesce => ExposesUnprotectedCollection(coalesce.Value)
                || ExposesUnprotectedCollection(coalesce.WhenNull),
            ISwitchExpressionOperation switchExpression => switchExpression.Arms.Any(arm =>
                ExposesUnprotectedCollection(arm.Value)),
            ITupleOperation tuple => tuple.Elements.Any(ExposesUnprotectedCollection),
            IDefaultValueOperation { Type.IsTupleType: true } defaultTuple =>
                ReadDefaultTupleFields(defaultTuple, []).Any(field => field.ExposesCollection()),
            IAwaitOperation awaited => HasUnprotectedType(awaited.Type) || ExposesUnprotectedCollection(awaited.Operation),
            IInvocationOperation invocation => ExposesInvocation(invocation),
            IArrayElementReferenceOperation element => ExposesArrayElement(element),
            IParameterReferenceOperation reference => ExposesParameter(reference),
            ILocalReferenceOperation local => ExposesSelectorTuple(local) ?? HasUnprotectedType(local.Type),
            IFieldReferenceOperation field => ExposesField(field),
            IPropertyReferenceOperation property => ExposesProperty(property),
            IObjectCreationOperation creation => ExposesCreation(creation, NoReplacedMembers),
            IAnonymousObjectCreationOperation anonymous => ExposesAnonymousInitializer(anonymous, NoReplacedMembers),
            IWithOperation copy => ExposesCopy(copy, NoReplacedMembers),
            ICollectionExpressionOperation collection => ExposesCollectionExpression(collection),
            _ => HasUnprotectedType(operation.Type)
        };
    }

    private bool ExposesParameter(IParameterReferenceOperation reference)
    {
        return ExposesSelectorTuple(reference) ?? ExposesParameterInput(reference);
    }

    private bool ExposesParameterInput(IParameterReferenceOperation reference)
    {
        var input = projectedInputs.GetValueOrDefault(reference.Parameter);
        return input?.ExposesCollection() == true || (input?.IsExact != true && HasUnprotectedType(reference.Type));
    }

    private bool ExposesField(IFieldReferenceOperation field)
    {
        if (ExposesSelectorTuple(field) is { } exposes)
        {
            return exposes;
        }

        if (ReadTupleElement(field) is not { } value)
        {
            return HasUnprotectedType(field.Type);
        }

        var target = GetTupleProjectionType(field);
        if (!SymbolEqualityComparer.Default.Equals(value.Type, target))
        {
            var conversion = value.SemanticModel!.ClassifyConversion((ExpressionSyntax)value.Syntax, target, isExplicitInSource: true);
            return ExposesConvertedValue(value, target, conversion.MethodSymbol);
        }

        return ExposesUnprotectedCollection(value);
    }

    private bool ExposesCollectionExpression(ICollectionExpressionOperation collection)
    {
        if (collection.Type is INamedTypeSymbol type && types.IsImmutableCollectionType(type))
        {
            return types.ContainsMutableCollection(type) || collection.Elements.Any(ExposesCopiedElement);
        }

        return HasUnprotectedType(collection.Type) || collection.Elements.Any(ExposesElement);
    }

    private static ICollectionExpressionOperation? GetCollectionExpression(IOperation? operation)
    {
        return (operation is IConversionOperation { OperatorMethod: null } conversion ? conversion.Operand : operation)
            as ICollectionExpressionOperation;
    }

    private static IOperation GetArgument(IInvocationOperation invocation, int ordinal)
    {
        return invocation.Arguments.First(argument => argument.Parameter!.Ordinal == ordinal).Value;
    }

    private bool ExposesCollectionArgument(IArgumentOperation argument)
    {
        var parameterType = argument.Parameter!.OriginalDefinition.Type;
        return parameterType.TypeKind != TypeKind.TypeParameter && types.IsCollection(parameterType)
            ? ExposesCopiedElements(argument.Value)
            : ExposesUnprotectedCollection(argument.Value);
    }

    private bool HasUnprotectedType(ITypeSymbol? type)
    {
        return type is not null && types.ContainsUnprotectedCollection(type);
    }
}
