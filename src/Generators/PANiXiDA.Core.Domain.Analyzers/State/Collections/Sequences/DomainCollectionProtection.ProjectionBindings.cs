using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class ProjectionInput(Func<bool> exposesCollection, Func<ITypeSymbol, bool> exposesFilteredCollection,
        IOperation? value = null, bool exact = true, ImmutableDictionary<ISymbol, ProjectionInput>? bindings = null,
        ImmutableArray<ImmutableArray<IndexedMutation>> indexedMutations = default, Func<ITypeSymbol, bool>? exposesErasedTuple = null)
    {
        public IOperation? Value => exact ? value : null;

        public IOperation? PossibleValue => value;

        public bool IsExact => exact;

        public ImmutableDictionary<ISymbol, ProjectionInput> Bindings { get; } = bindings ?? NoProjectionInputs;

        public ImmutableArray<ImmutableArray<IndexedMutation>> IndexedMutations { get; } = indexedMutations.IsDefault ? [] : indexedMutations;

        public bool ExposesCollection(ITypeSymbol? filterType = null) => filterType is null
            ? exposesCollection() : exposesFilteredCollection(filterType);

        public bool ExposesErasedTuple(ITypeSymbol type) => exposesErasedTuple!(type);

        public ProjectionInput WithoutExactValue() =>
            new(exposesCollection, exposesFilteredCollection, value, exact: false, Bindings, IndexedMutations, exposesErasedTuple);

        public ProjectionInput WithIndexedMutations(ImmutableArray<IndexedMutation> mutations) =>
            new(exposesCollection, exposesFilteredCollection, value, exact, Bindings, IndexedMutations.Add(mutations), exposesErasedTuple);
    }

    private sealed class ProjectionSelector(IAnonymousFunctionOperation operation, ImmutableArray<ISymbol> writtenVariables)
    {
        public IAnonymousFunctionOperation Operation { get; } = operation;

        public ImmutableArray<ISymbol> WrittenVariables { get; } = writtenVariables;
    }

    private readonly struct BoundConstant(object? value, ITypeSymbol? type)
    {
        public object? Value { get; } = value;

        public ITypeSymbol? Type { get; } = type;
    }

    private bool RequiresAdditionalBinding(ProjectionInput input)
    {
        return !input.IndexedMutations.IsEmpty || ReferencesOtherBindings(input.Value!);

        bool ReferencesOtherBindings(IOperation value) => value.DescendantsAndSelf().Any(ReferencesOtherBinding);

        bool ReferencesOtherBinding(IOperation operation)
        {
            switch (operation)
            {
                case IParameterReferenceOperation reference:
                    return !ReferenceEquals(input.Bindings.GetValueOrDefault(reference.Parameter), projectedInputs.GetValueOrDefault(reference.Parameter));
                case ILocalReferenceOperation local:
                    var source = ResolveSelectorLocal(local);
                    return source != local && ReferencesOtherBindings(source);
                default:
                    return false;
            }
        }
    }

    private ProjectionInput CreateExactProjectionInput(IOperation element)
    {
        element = ResolveSelectorLocal(element);
        return new ProjectionInput(() => ExposesUnprotectedCollection(element), type => ExposesTypeFilteredElement(element, type),
            element, bindings: projectedInputs);
    }

    private ProjectionInput CreateProjectionInput(IOperation source)
    {
        return new ProjectionInput(() => ExposesCopiedElements(source), type => ExposesTypeFilteredSource(source, type),
            exposesErasedTuple: type => ExposesErasedSequenceTuple(source, type));
    }

    private DomainCollectionProtection BindProjection(ProjectionSelector selector, ProjectionInput input, ProjectionInput? item = null)
    {
        var parameters = selector.Operation.Symbol.Parameters;
        var bindings = projectedInputs.SetItems(input.Bindings).SetItem(parameters[0], input);
        if (item is not null)
        {
            bindings = bindings.SetItems(item.Bindings).SetItem(parameters[1], item);
        }

        foreach (var variable in selector.WrittenVariables)
        {
            if (bindings.TryGetValue(variable, out var written))
            {
                bindings = bindings.SetItem(variable, written.WithoutExactValue());
            }
        }

        return new DomainCollectionProtection(types, bindings, activeIndexedAssignments);
    }

    private bool ExposesOpaqueProjection(IInvocationOperation invocation, ITypeSymbol? filterType)
    {
        return ExposesOpaqueProjection(invocation, invocation.TargetMethod.TypeArguments.Last(), filterType);
    }

    private bool ExposesOpaqueProjection(IOperation operation, ITypeSymbol resultType, ITypeSymbol? filterType)
    {
        var compilation = (CSharpCompilation)operation.SemanticModel!.Compilation;
        return types.ContainsUnprotectedCollection(resultType)
            && (filterType is null || IsTypeFilterConversion(compilation.ClassifyConversion(resultType, filterType)));
    }

    private bool ExposesProjectionValues(ProjectionSelector selector, ITypeSymbol? filterType)
    {
        return ReadProjectionValues(selector).Any(value => filterType is null ? ExposesUnprotectedCollection(value)
            : ExposesTypeFilteredElement(value, filterType));
    }

    private bool ExposesFlattenedValues(IOperation sequence, ITypeSymbol? filterType)
    {
        return filterType is null ? ExposesCopiedElements(sequence) : ExposesTypeFilteredSource(sequence, filterType);
    }

    private bool ExposesReturnedSequence(IOperation sequence, ITypeSymbol? filterType)
    {
        if (ReadProjectedIndexedSnapshot(sequence, afterReturn: true) is { Stages.Length: > 0 } snapshot)
        {
            return ReadIndexedProjectionInputs(snapshot.Elements, snapshot.Stages, snapshot.TracksContents, requireExact: false)!
                .Any(input => input.ExposesCollection(filterType));
        }

        return ExposesFlattenedValues(sequence, filterType);
    }

    private static ProjectionSelector? ReadProjectionSelector(IOperation operation)
    {
        if (operation is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation selector })
        {
            return null;
        }

        var syntax = selector.Body.Syntax;
        var model = selector.SemanticModel!;
        var flow = syntax is ExpressionSyntax expression
            ? model.AnalyzeDataFlow(expression)
            : model.AnalyzeDataFlow((StatementSyntax)syntax);
        return new ProjectionSelector(selector, flow!.WrittenInside);
    }

    private IEnumerable<IOperation> ReadProjectionValues(ProjectionSelector selector)
    {
        return ReadSelectorValues(selector.Operation.Body).SelectMany(value => ReadValueAlternatives(value, ReadProjectionConstant));
    }

    private BoundConstant? ReadProjectionConstant(IParameterSymbol parameter)
    {
        return projectedInputs.TryGetValue(parameter, out var input) && input.Value is { } value
            ? ReadBoundConstant(value, ReadProjectionConstant) : null;
    }

    private IOperation ResolveProjectionSource(IOperation operation)
    {
        operation = ResolveConditionalAccess(operation);
        while (operation is IParameterReferenceOperation parameter && projectedInputs.TryGetValue(parameter.Parameter, out var input)
            && input.Value is { } value)
        {
            operation = ResolveConditionalAccess(value);
        }

        return operation;
    }

    private IOperation ResolveProjectionValue(IOperation operation)
    {
        operation = ResolveProjectionSource(operation);
        while (operation is IConversionOperation conversion && PreservesValue(conversion))
        {
            operation = ResolveProjectionSource(conversion.Operand);
        }

        return operation;
    }

    private IOperation ResolveProjectionOutput(IOperation operation, IAnonymousFunctionOperation selector)
    {
        var value = ResolveIndexedReceiver(operation);
        return IsMutatedTupleParameter(value, selector) || ReadIndexedReceiverInputs(value).Any(input => !input.IndexedMutations.IsEmpty)
            ? value : ResolveProjectionValue(operation);
    }

    private static bool IsMutatedTupleParameter(IOperation operation, IAnonymousFunctionOperation selector) =>
        operation is IParameterReferenceOperation parameter && parameter.Parameter.Type.IsTupleType
        && ReadSelectorTupleWrites(parameter.Parameter, selector, new TupleSnapshots()) is not { Count: 0 };

    private IOperation? ReadPossibleProjectionSource(IParameterReferenceOperation parameter)
    {
        return projectedInputs.GetValueOrDefault(parameter.Parameter)?.PossibleValue;
    }

    private static IEnumerable<IOperation> ReadSelectorValues(IOperation operation)
    {
        return operation switch
        {
            IAnonymousFunctionOperation or ILocalFunctionOperation => [],
            IReturnOperation returned => returned.ChildOperations,
            _ => operation.ChildOperations.SelectMany(ReadSelectorValues)
        };
    }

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
