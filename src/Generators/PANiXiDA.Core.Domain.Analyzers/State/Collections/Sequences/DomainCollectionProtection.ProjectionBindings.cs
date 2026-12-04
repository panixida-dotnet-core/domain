using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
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
}
