using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class TupleSelectorFlow(ControlFlowGraph graph)
    {
        private readonly ILookup<(OperationKind Kind, int Start, int Length), (BasicBlock Block, int Index)> positions = graph.Blocks
            .SelectMany(block => ReadBlockOperations(block).Select((operation, index) => (operation, block, index)))
            .ToLookup(entry => PositionKey(entry.operation), entry => (entry.block, entry.index));

        public ControlFlowGraph Graph { get; } = graph;

        public bool IsAcyclic { get; } = graph.Blocks.All(block =>
            IsForward(block, block.FallThroughSuccessor) && IsForward(block, block.ConditionalSuccessor));

        public IEnumerable<(BasicBlock Block, int Index)> FindPositions(IOperation operation) => positions[PositionKey(operation)];

        public IEnumerable<(BasicBlock Block, int Index)> FindAssignmentPositions(IOperation operation) =>
            positions[(OperationKind.SimpleAssignment, operation.Syntax.SpanStart, operation.Syntax.Span.Length)];

        private static (OperationKind Kind, int Start, int Length) PositionKey(IOperation operation) =>
            (operation.Kind, operation.Syntax.SpanStart, operation.Syntax.Span.Length);

        private static bool IsForward(BasicBlock source, ControlFlowBranch? branch) =>
            (branch?.Destination?.Ordinal ?? int.MaxValue) > source.Ordinal;
    }
}
