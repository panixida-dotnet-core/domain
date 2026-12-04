using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static bool CanReachIndexedReadFromEntry(ControlFlowGraph graph, IOperation access,
        Lazy<ILookup<BasicBlock, int>> overwrites, Func<IOperation, IEnumerable<(BasicBlock Block, int Index)>>? findPositions = null)
    {
        var reads = findPositions is null ? FindFlowPositions(graph, access) : findPositions(access);
        return reads.Take(1).All(read =>
            read.Block.IsReachable && CanReachPosition((graph.Blocks[0], -1), read, overwrites.Value));
    }

    private static IOperation ResolveSelectorLocal(IOperation value) =>
        value is ILocalReferenceOperation ? ResolveIndexedReceiver(value, requireUnchangedValue: true) : value;

    private static IOperation ResolveCollectionValue(IOperation value) =>
        ResolveStableMethodLocal(ResolveSelectorLocal(ResolveConditionalAccess(value)));

    private static IOperation ResolveStableMethodLocal(IOperation value, Func<ILocalReferenceOperation, IOperation, bool>? canFollow = null)
    {
        while (value is ILocalReferenceOperation { Local.Type.IsTupleType: false } local && FindEnclosingSelector(local) is null)
        {
            var scope = ReadTupleOwner(local);
            if (canFollow?.Invoke(local, scope) == false || ReadLocalInitializer(local, scope) is not { } initializer
                || !IsStableIndexedAlias(local.Local, scope, requireUnchangedValue: true))
            {
                break;
            }

            value = initializer.Value;
        }

        return value;
    }

    private static IOperation ResolveIndexedReceiver(IOperation instance, IAnonymousFunctionOperation? owner = null,
        bool requireUnchangedValue = false)
    {
        instance = UnwrapPreservingConversions(instance);
        while (instance is ILocalReferenceOperation local && (owner ?? FindEnclosingSelector(local)) is { } selector)
        {
            if (ReadLocalInitializer(local, selector.Body) is not { } initializer
                || !IsStableIndexedAlias(local.Local, selector.Body, requireUnchangedValue))
            {
                break;
            }

            var initialValue = UnwrapPreservingConversions(initializer.Value);
            if (initialValue is IParameterReferenceOperation parameter
                && selector.Body.Descendants().OfType<IParameterReferenceOperation>().Any(reference =>
                    SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter.Parameter) && IsIndexedReceiverReassigned(reference)))
            {
                break;
            }

            instance = initialValue;
        }

        return instance;
    }

    private static IVariableInitializerOperation? ReadLocalInitializer(ILocalReferenceOperation local, IOperation scope)
    {
        return scope.Descendants().OfType<IVariableDeclaratorOperation>().FirstOrDefault(candidate =>
            candidate.Syntax.Span.End < local.Syntax.SpanStart && SymbolEqualityComparer.Default.Equals(candidate.Symbol, local.Local))?.Initializer;
    }

    private static bool IsStableIndexedAlias(ILocalSymbol alias, IOperation scope, bool requireUnchangedValue = false)
    {
        return alias.RefKind == RefKind.None && !scope.Descendants().OfType<ILocalReferenceOperation>().Any(reference =>
            SymbolEqualityComparer.Default.Equals(reference.Local, alias) && (requireUnchangedValue
                ? IsSelectorValueMutation(reference) : IsIndexedReceiverReassigned(reference)));
    }

    private static bool IsSelectorValueMutation(IOperation reference)
    {
        var target = ReadSelectorValueTarget(reference);
        return IsIndexedReceiverReassigned(target)
            || target.Parent is IIncrementOrDecrementOperation
            || target.Parent is IInvocationOperation { TargetMethod.IsReadOnly: false } && target.Type!.IsValueType;
    }

    private static IOperation ReadSelectorValueTarget(IOperation target)
    {
        while (target.Parent switch
        {
            IMemberReferenceOperation => true,
            IArrayElementReferenceOperation cell => cell.ArrayReference == target,
            _ => false
        })
        {
            target = target.Parent!;
        }

        return target;
    }

    private static bool IsIndexedReceiverReassigned(IOperation reference)
    {
        IOperation target = reference;
        while (target.Parent is ITupleOperation tuple)
        {
            target = tuple;
        }

        return (target.Parent is IAssignmentOperation assignment && assignment.Target == target)
            || reference.Syntax.Parent is RefExpressionSyntax or ArgumentSyntax { RefKindKeyword.RawKind: not 0 };
    }

    private static ControlFlowGraph? ReadSelectorFlow(IAnonymousFunctionOperation selector)
    {
        if (selector.Syntax.DescendantNodes().OfType<TryStatementSyntax>().Any())
        {
            return null;
        }

        var root = ReadOperationRoot(selector);
        var graph = ControlFlowGraph.Create(root.Syntax, root.SemanticModel!)!;
        return FindSelectorFlow(graph, selector.Syntax);
    }

    private static IOperation ReadOperationRoot(IOperation operation)
    {
        while (operation.Parent is { } parent)
        {
            operation = parent;
        }

        return operation;
    }

    private static ControlFlowGraph? FindSelectorFlow(ControlFlowGraph graph, SyntaxNode selector)
    {
        if (graph.OriginalOperation.Syntax.Span == selector.Span)
        {
            return graph;
        }

        return graph.Blocks.SelectMany(ReadBlockOperations).OfType<IFlowAnonymousFunctionOperation>()
            .Where(function => function.Syntax.Span.Contains(selector.Span))
            .Select(function => FindSelectorFlow(graph.GetAnonymousFunctionControlFlowGraph(function), selector)).FirstOrDefault();
    }

    private static IEnumerable<IOperation> ReadBlockOperations(BasicBlock block)
    {
        var operations = block.BranchValue is { } branch ? block.Operations.Add(branch) : block.Operations;
        return operations.SelectMany(ReadEvaluationOperations);
    }

    private static IEnumerable<IOperation> ReadEvaluationOperations(IOperation operation)
    {
        return operation.ChildOperations.SelectMany(child => ReadEvaluationOperations(child)).Append(operation);
    }

    private static bool CanReachIndexedRead(ControlFlowGraph? graph, IAssignmentOperation assignment, IOperation access,
        Lazy<ILookup<BasicBlock, int>> overwrites, Func<IOperation, IEnumerable<(BasicBlock Block, int Index)>>? findPositions = null)
    {
        var precedes = assignment.Syntax.Span.End <= access.Syntax.SpanStart;
        if (graph is null)
        {
            return precedes;
        }

        findPositions ??= operation => FindFlowPositions(graph, operation);
        var writes = findPositions(assignment).Concat(findPositions(assignment.Value)).Take(1);
        var reads = findPositions(access).Take(1);
        return writes.SelectMany(write => reads.Select(read =>
                write.Block.IsReachable && read.Block.IsReachable && CanReachPosition(write, read, overwrites.Value)))
            .DefaultIfEmpty(precedes).All(reachable => reachable);
    }

    private static IEnumerable<(BasicBlock Block, int Index)> FindFlowPositions(ControlFlowGraph graph, IOperation operation)
    {
        return graph.Blocks.SelectMany(block => ReadBlockOperations(block).Select((candidate, index) => (candidate, index))
            .Where(entry => entry.candidate.Kind == operation.Kind && entry.candidate.Syntax.Span == operation.Syntax.Span)
            .Select(entry => (block, entry.index)));
    }

    private static bool CanReachPosition((BasicBlock Block, int Index) start, (BasicBlock Block, int Index) target,
        ILookup<BasicBlock, int> overwrites)
    {
        var pending = new Stack<(BasicBlock Block, int After)>();
        var visited = new HashSet<(BasicBlock Block, int After)>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            var (block, after) = pending.Pop();
            var overwrite = overwrites[block].Where(index => index > after).DefaultIfEmpty(int.MaxValue).Min();
            if (block == target.Block && target.Index > after && target.Index < overwrite)
            {
                return true;
            }

            if (overwrite == int.MaxValue && visited.Add((block, after)))
            {
                Push(block.FallThroughSuccessor);
                Push(block.ConditionalSuccessor);
            }
        }

        return false;

        void Push(ControlFlowBranch? branch)
        {
            if (branch?.Destination is { } destination)
            {
                pending.Push((destination, -1));
            }
        }
    }

    private static IAnonymousFunctionOperation? FindEnclosingSelector(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            switch (parent)
            {
                case IAnonymousFunctionOperation selector:
                    return selector;
                case ILocalFunctionOperation:
                    return null;
            }
        }

        return null;
    }

    private static bool IsImmediateIndexedReplacement(IAssignmentOperation assignment, IOperation access)
    {
        var parent = access.Parent;
        while (parent is IConversionOperation conversion && PreservesValue(conversion))
        {
            parent = parent.Parent;
        }

        return assignment is ISimpleAssignmentOperation
            && assignment.Parent is IExpressionStatementOperation { Parent: IBlockOperation block } statement
            && parent is IReturnOperation returned && ReferenceEquals(returned.Parent, block)
            && block.Operations.IndexOf(returned) == block.Operations.IndexOf(statement) + 1;
    }
}
