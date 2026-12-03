using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private static (IOperation Root, ImmutableArray<string> Path)[] ReadTupleStoragePaths(
        IOperation value, ImmutableArray<string> componentPath, TupleSnapshots snapshots)
    {
        var (root, path) = ReadTupleMemberPath(value);
        path = path.AddRange(componentPath);
        return root is ILocalReferenceOperation { Local.RefKind: not RefKind.None } alias
            ? CollectTupleAliasStorage(alias, path, snapshots) : [(root, path)];
    }

    private static (IOperation Root, ImmutableArray<string> Path)[] CollectTupleAliasStorage(
        ILocalReferenceOperation alias, ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var pending = new Stack<(IOperation Value, ImmutableArray<string> Path)>();
        var visited = new HashSet<(ILocalReferenceOperation Reference, string Path)>();
        var storage = new Dictionary<(ISymbol? Symbol, string Path), (IOperation Root, ImmutableArray<string> Path)>();
        pending.Push((alias, path));
        while (pending.Count > 0)
        {
            var (value, suffix) = pending.Pop();
            var (root, prefix) = ReadTupleMemberPath(value);
            var currentPath = prefix.AddRange(suffix);
            var pathKey = string.Join(TuplePathSeparator, currentPath);
            if (root is ILocalReferenceOperation { Local.RefKind: not RefKind.None } reference)
            {
                if (!visited.Add((reference, pathKey)))
                {
                    continue;
                }

                var bindings = ReadTupleAliasBindings(reference, snapshots);
                if (bindings.Length > 0)
                {
                    foreach (var binding in bindings)
                    {
                        pending.Push((binding, currentPath));
                    }

                    continue;
                }
            }

            storage[(ReadReferenceSymbol(root), pathKey)] = (root, currentPath);
        }

        return [.. storage.Values.DefaultIfEmpty((alias, path))];
    }

    private static IOperation[] ReadTupleAliasBindings(ILocalReferenceOperation alias, TupleSnapshots snapshots)
    {
        if (!snapshots.AliasBindings.TryGetValue(alias, out var bindings))
        {
            bindings = [.. ReadReachingAliasValues(alias, snapshots).SelectMany(value => ReadValueAlternatives(value, readConstant: null))];
            snapshots.AliasBindings.Add(alias, bindings);
        }

        return bindings;
    }

    private static IEnumerable<IOperation> ReadReachingAliasValues(ILocalReferenceOperation alias, TupleSnapshots snapshots)
    {
        var owner = ReadTupleOwner(alias);
        if (ReadLocalInitializer(alias, owner) is not { } initializer)
        {
            return [];
        }

        var assignments = owner.Descendants().OfType<ISimpleAssignmentOperation>()
            .Where(assignment => assignment.IsRef && SymbolEqualityComparer.Default.Equals(ReadReferenceSymbol(assignment.Target), alias.Local))
            .ToArray();
        if (assignments.Length == 0)
        {
            return [initializer.Value];
        }

        var flow = owner is IAnonymousFunctionOperation selector ? ReadTupleSelectorFlow(selector, snapshots) : ReadTupleLocalFlow(owner, snapshots);
        var bindings = assignments.Select(assignment => (Position: (IOperation)assignment, assignment.Value))
            .Prepend((initializer.Parent!, initializer.Value));

        return ReadReachingAliasBindings(alias, bindings, flow).Select(binding => binding.Value);
    }

    private static IEnumerable<(IOperation Position, IOperation Value)> ReadReachingAliasBindings(ILocalReferenceOperation alias,
        IEnumerable<(IOperation Position, IOperation Value)> bindings, TupleSelectorFlow? flow)
    {
        if (flow is null)
        {
            return bindings.Where(binding => MayReachAliasUse(binding.Position, alias));
        }

        var reads = flow.FindPositions(alias).ToArray();
        var positions = bindings.Select(binding => (Binding: binding, Positions: flow.FindAssignmentPositions(binding.Position).ToArray())).ToArray();
        var overwrites = positions.SelectMany(binding => binding.Positions).ToLookup(position => position.Block, position => position.Index);
        return positions.Where(candidate => candidate.Positions.SelectMany(start => reads.Select(read =>
                start.Block.IsReachable && read.Block.IsReachable && CanReachPosition(start, read, overwrites)))
            .DefaultIfEmpty(MayReachAliasUse(candidate.Binding.Position, alias)).Any(reaches => reaches)).Select(candidate => candidate.Binding);
    }

    private static bool MayReachAliasUse(IOperation binding, ILocalReferenceOperation alias) =>
        binding is not IAssignmentOperation assignment || MayReachTupleRead(assignment, alias);

    private static bool IsTupleAliasBinding(IOperation target)
    {
        while (target.Parent is IConditionalOperation conditional)
        {
            target = conditional;
        }

        return target.Parent is ISimpleAssignmentOperation { IsRef: true }
            or IVariableInitializerOperation { Parent: IVariableDeclaratorOperation { Symbol.RefKind: not RefKind.None } };
    }
}
