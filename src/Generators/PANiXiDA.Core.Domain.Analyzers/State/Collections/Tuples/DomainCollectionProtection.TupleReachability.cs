using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class TupleReachability(IOperation read, List<TupleWrite> writes,
        TupleSelectorFlow flow, HashSet<IAssignmentOperation> nonNullCoalesces)
    {
        private readonly Dictionary<(string Path, IOperation? Target, bool ClearsNull), bool> reachability = [];

        public bool ReachesRead(ImmutableArray<string> leaf, TupleWrite? write, bool clearsNull = false)
        {
            var key = (string.Join(TuplePathSeparator, leaf), write?.Target, clearsNull);
            if (reachability.TryGetValue(key, out var known))
            {
                return known;
            }

            var overwrites = new Lazy<ILookup<BasicBlock, int>>(() => writes
                .SelectMany(candidate => OverwritePositions(candidate, leaf, clearsNull)).ToLookup(position => position.Block, position => position.Index));
            var reaches = write is { } start
                ? !OverwrittenInDeconstruction(start, leaf) && CanReachIndexedRead(flow.Graph, start.Assignment, read, overwrites, flow.FindPositions)
                : CanReachIndexedReadFromEntry(flow.Graph, read, overwrites, flow.FindPositions);
            reachability.Add(key, reaches);
            return reaches;
        }

        public IEnumerable<TuplePayload> RetainReachingPayloads(IEnumerable<TuplePayload> payloads, TupleWrite? write)
        {
            foreach (var leaf in payloads.Where(leaf => ReachesRead(leaf.Path, write)))
            {
                if (nonNullCoalesces.Count == 0 || leaf.IsKnownNonNull() || ReachesRead(leaf.Path, write, clearsNull: true))
                {
                    yield return leaf;
                }
                else if (!leaf.IsKnownNull())
                {
                    yield return leaf.WithoutNull();
                }
            }
        }

        private bool OverwrittenInDeconstruction(TupleWrite start, ImmutableArray<string> leaf) =>
            start.Assignment is IDeconstructionAssignmentOperation && writes.Any(candidate => candidate.CanOverwrite && candidate.Assignment == start.Assignment
                && candidate.Target.Syntax.SpanStart > start.Target.Syntax.SpanStart && leaf.AsSpan().StartsWith(candidate.Path.AsSpan()));

        private IEnumerable<(BasicBlock Block, int Index)> OverwritePositions(TupleWrite candidate, ImmutableArray<string> leaf, bool clearsNull)
        {
            if (!candidate.CanOverwrite)
            {
                return [];
            }

            if (candidate.Assignment is ISimpleAssignmentOperation or IDeconstructionAssignmentOperation
                && leaf.AsSpan().StartsWith(candidate.Path.AsSpan()))
            {
                return flow.FindPositions(candidate.Assignment);
            }

            return clearsNull && nonNullCoalesces.Contains(candidate.Assignment) && leaf.AsSpan().SequenceEqual(candidate.Path.AsSpan())
                ? flow.FindPositions(candidate.Assignment.Target) : [];
        }
    }
}
