using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static TupleSelectorFlow? ReadTupleSelectorFlow(IAnonymousFunctionOperation selector, TupleSnapshots snapshots)
    {
        if (snapshots.Flows.TryGetValue(selector, out var cached))
        {
            return cached;
        }

        if (ReadSelectorFlow(selector) is not { } graph)
        {
            return null;
        }

        var flow = new TupleSelectorFlow(graph);
        snapshots.Flows.Add(selector, flow);
        return flow;
    }

    private static TupleSelectorFlow? ReadTupleLocalFlow(IOperation owner, TupleSnapshots snapshots)
    {
        if (snapshots.Flows.TryGetValue(owner, out var cached))
        {
            return cached;
        }

        if (owner is ILocalFunctionOperation || owner.Syntax.DescendantNodes().OfType<TryStatementSyntax>().Any())
        {
            return null;
        }

        var flow = new TupleSelectorFlow(ControlFlowGraph.Create(owner.Syntax, owner.SemanticModel!)!);
        snapshots.Flows.Add(owner, flow);
        return flow;
    }

    private static IOperation ReadTupleOwner(IOperation operation)
    {
        while (operation is not (IAnonymousFunctionOperation or ILocalFunctionOperation) && operation.Parent is { } parent)
        {
            operation = parent;
        }

        return operation;
    }
}
