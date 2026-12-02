using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class TupleAliasResolution
    {
        public HashSet<IOperation> ActiveReferences { get; } = [];

        public int CyclesEncountered { get; set; }
    }

    private static (IOperation Root, ImmutableArray<string> Path)[] ReadTupleStoragePaths(
        IOperation value, ImmutableArray<string> componentPath, TupleSnapshots snapshots, TupleAliasResolution? resolution = null)
    {
        var (root, path) = ReadTupleMemberPath(value);
        path = path.AddRange(componentPath);
        if (root is not ILocalReferenceOperation { Local.RefKind: not RefKind.None } alias)
        {
            return [(root, path)];
        }

        var key = (alias, string.Join(".", path));
        if (snapshots.AliasStorage.TryGetValue(key, out var cached))
        {
            return cached;
        }

        resolution ??= new TupleAliasResolution();
        if (!resolution.ActiveReferences.Add(alias))
        {
            resolution.CyclesEncountered++;
            return [(root, path)];
        }

        var previousCycles = resolution.CyclesEncountered;
        var resolved = ReadReachingAliasValues(alias, snapshots).SelectMany(value => ReadValueAlternatives(value, readConstant: null))
            .SelectMany(value => ReadTupleStoragePaths(value, path, snapshots, resolution))
            .GroupBy(storage => (ReadReferenceSymbol(storage.Root), string.Join(".", storage.Path))).Select(group => group.First()).ToArray();
        resolution.ActiveReferences.Remove(alias);

        var storage = resolved.Length == 0 ? [(root, path)] : resolved;
        if (resolution.CyclesEncountered == previousCycles)
        {
            snapshots.AliasStorage.Add(key, storage);
        }

        return storage;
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
