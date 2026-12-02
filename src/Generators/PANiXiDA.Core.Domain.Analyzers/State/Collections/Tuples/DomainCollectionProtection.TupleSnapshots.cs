using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private sealed class TupleSnapshots
    {
        private Dictionary<ImmutableHashSet<IOperation>, int>? writeContexts;

        public Dictionary<IOperation, TupleSelectorFlow> Flows { get; } = [];

        public Dictionary<ILocalReferenceOperation, IOperation[]> AliasBindings { get; } = [];

        public Dictionary<(IOperation Read, ISymbol Storage, string Path, ImmutableDictionary<ISymbol, ProjectionInput> Bindings,
            int WriteContext), TuplePayload[]> Payloads
        { get; } = [];

        public int GetWriteContext(ImmutableHashSet<IOperation> assignments)
        {
            writeContexts ??= new(new TupleAssignmentSetComparer());
            if (!writeContexts.TryGetValue(assignments, out var context))
            {
                context = writeContexts.Count + 1;
                writeContexts.Add(assignments, context);
            }

            return context;
        }
    }

    private sealed class TupleAssignmentSetComparer : IEqualityComparer<ImmutableHashSet<IOperation>>
    {
        public bool Equals(ImmutableHashSet<IOperation>? first, ImmutableHashSet<IOperation>? second) => first!.SetEquals(second!);

        public int GetHashCode(ImmutableHashSet<IOperation> assignments)
        {
            var hash = assignments.Count;
            foreach (var assignment in assignments)
            {
                hash ^= assignments.KeyComparer.GetHashCode(assignment);
            }

            return hash;
        }
    }

    private readonly struct TupleWrite(ImmutableArray<string> path, IAssignmentOperation assignment,
        IOperation target, ImmutableArray<string> sourcePath = default, ITypeSymbol? sourceType = null, IMethodSymbol? outputConversion = null,
        bool canOverwrite = true)
    {
        public ImmutableArray<string> Path { get; } = path;

        public IAssignmentOperation Assignment { get; } = assignment;

        public IOperation Target { get; } = target;

        public ImmutableArray<string> SourcePath { get; } = sourcePath;

        public ITypeSymbol? SourceType { get; } = sourceType;

        public IMethodSymbol? OutputConversion { get; } = outputConversion;

        public bool CanOverwrite { get; } = canOverwrite;

        public TupleWrite WithConditionalTarget() => new(Path, Assignment, Target, SourcePath, SourceType, OutputConversion, canOverwrite: false);
    }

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

    private sealed class TupleReachability(IOperation read, List<TupleWrite> writes,
        TupleSelectorFlow flow, HashSet<IAssignmentOperation> nonNullCoalesces)
    {
        private readonly Dictionary<(string Path, IOperation? Target, bool ClearsNull), bool> reachability = [];

        public bool ReachesRead(ImmutableArray<string> leaf, TupleWrite? write, bool clearsNull = false)
        {
            var key = (string.Join(".", leaf), write?.Target, clearsNull);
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

    private bool? ExposesSelectorTuple(IOperation read, ITypeSymbol? filterType = null)
    {
        bool? exposes = null;
        foreach (var leaf in ReadSelectorTuplePayloads(read) ?? [])
        {
            if (ExposesTuplePayload(read, leaf, filterType))
            {
                return true;
            }

            exposes = false;
        }

        return exposes;
    }

    private static bool ExposesTuplePayload(IOperation read, TuplePayload leaf, ITypeSymbol? filterType)
    {
        if (filterType is null)
        {
            return leaf.ExposesCollection();
        }

        if (leaf.BoxedTupleDepth == 0 && leaf.BoxedTupleType is { } boxedType)
        {
            var compilation = (CSharpCompilation)read.SemanticModel!.Compilation;
            return IsTypeFilterConversion(compilation.ClassifyConversion(boxedType, filterType)) && leaf.ExposesCollection();
        }

        if (!read.Type!.IsTupleType && leaf.Path.IsEmpty && leaf.KnownExposure is null)
        {
            return leaf.CanContainCollection() && leaf.Analysis.ExposesTypeFilteredElement(leaf.Value, filterType);
        }

        return !IsScalar(filterType) && ReadTypeFilterMatch(read, filterType) != false && leaf.ExposesCollection();
    }

    private IEnumerable<TuplePayload>? ReadSelectorTuplePayloads(IOperation read, TupleSnapshots? snapshots = null,
        ImmutableArray<string> componentPath = default)
    {
        snapshots ??= new TupleSnapshots();
        var path = componentPath.IsDefault ? [] : componentPath;
        var candidates = ReadTupleStoragePaths(read, path, snapshots)
            .Select(storage => ReadTupleStoragePayloads(read, storage.Root, storage.Path, snapshots)).ToArray();
        if (candidates.Length == 1)
        {
            return candidates[0];
        }

        var unknown = new Lazy<IEnumerable<TuplePayload>>(() => SelectTuplePath(ReadOpaqueTupleFields(read, read.Type!, []), path));
        return candidates.SelectMany(payloads => payloads ?? unknown.Value);
    }

    private IEnumerable<TuplePayload>? ReadTupleStoragePayloads(IOperation read, IOperation root,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        if (root is IDefaultValueOperation { Type.IsTupleType: true } defaultTuple)
        {
            return SelectTuplePath(ReadDefaultTupleFields(defaultTuple, []), path);
        }

        if (root is IInvocationOperation { Type.IsTupleType: true } invocation && types.IsEnumerableElementOperator(invocation.TargetMethod))
        {
            return SelectTuplePath(ReadSelectedTuplePayloads(invocation, invocation.Type!, [], snapshots), path);
        }

        if (ReadTaskTuplePayloads(root, [], snapshots) is { } taskResult)
        {
            return SelectTuplePath(taskResult, path);
        }

        if (ReadReferenceSymbol(root) is not { } symbol)
        {
            return null;
        }

        if (FindEnclosingSelector(root) is not { } selector)
        {
            return root is ILocalReferenceOperation { Local.Type.IsTupleType: true } local
                ? ReadLocalTupleSnapshot(read, local, path, snapshots) : null;
        }

        if (ReadSelectorTupleInitializer(root, selector, snapshots) is not { } initializer
            || ReadSelectorTupleWrites(symbol, selector, snapshots) is not { } writes)
        {
            return null;
        }

        return ReadTupleSelectorFlow(selector, snapshots) is { } selectorFlow
            ? ReadTupleSnapshot(read, symbol, path, initializer, writes, selectorFlow, snapshots)
            : ReadTupleSnapshotWithoutFlow(read, path, initializer, writes, snapshots);
    }

    private IEnumerable<TuplePayload>? ReadSelectorTupleInitializer(IOperation root, IAnonymousFunctionOperation selector, TupleSnapshots snapshots)
    {
        if (root is ILocalReferenceOperation { Local: { RefKind: RefKind.None, Type.IsTupleType: true } } local
            && ReadLocalInitializer(local, selector.Body) is { } initializer)
        {
            return ReadTuplePayloads(initializer.Value, [], snapshots);
        }

        if (root is not IParameterReferenceOperation { Parameter: { RefKind: RefKind.None, Type.IsTupleType: true } } parameter
            || !projectedInputs.TryGetValue(parameter.Parameter, out var input))
        {
            return null;
        }

        if (input.PossibleValue is { } value)
        {
            var projected = new DomainCollectionProtection(types, projectedInputs.SetItems(input.Bindings), activeIndexedAssignments);
            return projected.ReadTuplePayloads(value, [], snapshots);
        }

        var type = parameter.Parameter.Type;
        return ReadSequenceTupleFields(parameter, type, [], () => input.ExposesErasedTuple(type));
    }

    private TuplePayload[] ReadTupleSnapshot(IOperation read, ISymbol storage, ImmutableArray<string> path, IEnumerable<TuplePayload> initializer,
        List<TupleWrite> writes, TupleSelectorFlow selectorFlow, TupleSnapshots snapshots)
    {
        var writeContext = selectorFlow.IsAcyclic ? 0 : snapshots.GetWriteContext(activeIndexedAssignments);
        var key = (read, storage, string.Join(".", path), projectedInputs, writeContext);
        if (snapshots.Payloads.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var nonNullCoalesces = new HashSet<IAssignmentOperation>(writes.Where(write => write.CanOverwrite)
            .Select(write => write.Assignment).OfType<ICoalesceAssignmentOperation>()
            .Where(write => write.Syntax.Span.End <= read.Syntax.SpanStart && IsKnownNonNullTupleValue(write.Value)));
        var reachability = new TupleReachability(read, writes, selectorFlow, nonNullCoalesces);
        var initialPayloads = reachability.ReachesRead([], write: null)
            ? reachability.RetainReachingPayloads(initializer, write: null) : [];
        var written = writes.Where(write => !activeIndexedAssignments.Contains(write.Assignment)).SelectMany(ReadReachingPayloads);
        var payloads = SelectTuplePath(initialPayloads.Concat(written), path);
        var seen = new HashSet<(string Path, IOperation Value, ImmutableDictionary<ISymbol, ProjectionInput> Bindings, bool? KnownExposure,
            bool? NonNull, ITypeSymbol? BoxedTupleType, int BoxedTupleDepth, int WriteContext)>();
        var snapshot = payloads.Where(leaf => seen.Add((string.Join(".", leaf.Path), leaf.Value, leaf.Analysis.projectedInputs,
            leaf.KnownExposure, leaf.NonNull, leaf.BoxedTupleType, leaf.BoxedTupleDepth,
            selectorFlow.IsAcyclic ? 0 : snapshots.GetWriteContext(leaf.Analysis.activeIndexedAssignments)))).ToArray();
        snapshots.Payloads.Add(key, snapshot);
        return snapshot;

        IEnumerable<TuplePayload> ReadReachingPayloads(TupleWrite write)
        {
            if (!reachability.ReachesRead(write.Path, write))
            {
                return [];
            }

            var analysis = new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments.Add(write.Assignment));
            if (write.Assignment is ICoalesceAssignmentOperation
                && analysis.ReadTupleSnapshot(write.Target, storage, write.Path, initializer, writes, selectorFlow, snapshots) is { Length: > 0 } previous
                && previous.All(leaf => leaf.IsKnownNonNull()))
            {
                return [];
            }

            return reachability.RetainReachingPayloads(analysis.ReadWrittenTuplePayloads(write, snapshots), write);
        }
    }

    private IEnumerable<TuplePayload> ReadTupleSnapshotWithoutFlow(IOperation read, ImmutableArray<string> path,
        IEnumerable<TuplePayload> initializer, List<TupleWrite> writes, TupleSnapshots snapshots)
    {
        var immediate = writes.FirstOrDefault(write => write.CanOverwrite && IsImmediateIndexedReplacement(write.Assignment, read));
        var written = writes.Where(write => !activeIndexedAssignments.Contains(write.Assignment) && MayReachTupleRead(write.Assignment, read))
            .SelectMany(write =>
            {
                var analysis = new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments.Add(write.Assignment));
                return analysis.ReadWrittenTuplePayloads(write, snapshots)
                    .Where(leaf => write.Assignment == immediate.Assignment || RetainsEarlierPayload(leaf));
            });
        return SelectTuplePath(initializer.Where(RetainsEarlierPayload).Concat(written), path);

        bool RetainsEarlierPayload(TuplePayload leaf) =>
            immediate.Assignment is null || !leaf.Path.AsSpan().StartsWith(immediate.Path.AsSpan());
    }

    private static bool MayReachTupleRead(IAssignmentOperation assignment, IOperation read)
    {
        return assignment.Syntax.Span.End <= read.Syntax.SpanStart || read.Syntax.Ancestors()
            .TakeWhile(node => node is not AnonymousFunctionExpressionSyntax).OfType<StatementSyntax>().Any(loop => loop is WhileStatementSyntax or DoStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax
                && loop.Span.Contains(assignment.Syntax.Span));
    }

    private static IEnumerable<TuplePayload> SelectTuplePath(IEnumerable<TuplePayload> payloads, ImmutableArray<string> path) =>
        payloads.Where(leaf => leaf.Path.AsSpan().StartsWith(path.AsSpan()))
            .Select(leaf => leaf.WithPath(leaf.Path.RemoveRange(0, path.Length)));

    private IEnumerable<TuplePayload> ReadWrittenTuplePayloads(TupleWrite write, TupleSnapshots snapshots)
    {
        if (write.SourceType is not { } sourceType)
        {
            return ReadTuplePayloads(write.Assignment.Value, write.Path, snapshots);
        }

        if (!write.SourcePath.IsDefault)
        {
            return ReadDeconstructedTuplePayloads(write, snapshots);
        }

        var exposes = ExposesUnprotectedProjection(sourceType, write.Target.Type!, write.OutputConversion);
        return [new TuplePayload(write.Path, write.Assignment.Value, this, exposes)];
    }

    private IEnumerable<TuplePayload> ReadDeconstructedTuplePayloads(TupleWrite write, TupleSnapshots snapshots)
    {
        var sourcePath = write.SourcePath;
        var target = write.Target.Type!;
        var compilation = (CSharpCompilation)write.Assignment.SemanticModel!.Compilation;
        foreach (var leaf in ReadTuplePayloads(write.Assignment.Value, [], snapshots))
        {
            if (leaf.Path.AsSpan().StartsWith(sourcePath.AsSpan()))
            {
                var converted = ConvertTuplePayload(leaf, compilation, write.SourceType!, target, sourcePath.Length);
                yield return converted.WithPath(write.Path.AddRange(converted.Path.RemoveRange(0, sourcePath.Length)));
            }
            else if (sourcePath.AsSpan().StartsWith(leaf.Path.AsSpan()))
            {
                var exposes = HasUnprotectedType(target) || types.HasErasedType(target) && leaf.ExposesCollection();
                yield return new TuplePayload(write.Path, leaf.Value, leaf.Analysis, exposes);
            }
        }
    }

    private bool IsKnownNonNullTupleValue(IOperation value)
    {
        value = ResolveProjectionValue(value);
        if (value is IConditionalOperation conditional)
        {
            return IsKnownNonNullTupleValue(conditional.WhenTrue) && IsKnownNonNullTupleValue(conditional.WhenFalse!);
        }

        return IsKnownNonNull(value) || value.Type is { IsValueType: true } type && SymbolEqualityComparer.Default.Equals(type, UnwrapNullableType(type));
    }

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

    private static List<TupleWrite>? ReadSelectorTupleWrites(ISymbol symbol, IAnonymousFunctionOperation selector, TupleSnapshots snapshots) =>
        ReadTupleWrites(symbol, selector.Body, selector, snapshots);

    private static List<TupleWrite>? ReadTupleWrites(ISymbol symbol, IOperation scope, IOperation owner, TupleSnapshots snapshots)
    {
        var writes = new List<TupleWrite>();
        foreach (var reference in scope.Descendants().Where(reference =>
            (SymbolEqualityComparer.Default.Equals(ReadReferenceSymbol(reference), symbol)
                || reference is ILocalReferenceOperation { Local.RefKind: not RefKind.None }) && IsSelectorValueMutation(reference)))
        {
            var target = ReadSelectorValueTarget(reference);
            if (IsTupleAliasBinding(target))
            {
                continue;
            }

            var targets = ReadTupleStoragePaths(reference, [], snapshots);
            var prefixes = targets.Where(storage => SymbolEqualityComparer.Default.Equals(ReadReferenceSymbol(storage.Root), symbol))
                .Select(storage => storage.Path).ToArray();
            if (prefixes.Length == 0)
            {
                continue;
            }

            var (root, path) = ReadTupleMemberPath(target);
            if (root != reference || ReadTupleOwner(target) != owner)
            {
                return null;
            }

            var exact = targets.Length == 1;
            if (!prefixes.All(prefix => AddTupleWrite(target, prefix.AddRange(path), exact, writes)))
            {
                return null;
            }
        }

        return writes;
    }

    private static bool AddTupleWrite(IOperation target, ImmutableArray<string> path, bool exact, List<TupleWrite> writes)
    {
        var assignment = target.Parent is ISimpleAssignmentOperation or ICoalesceAssignmentOperation
            ? new TupleWrite(path, (IAssignmentOperation)target.Parent, target) : ReadDeconstructionWrite(target, path);
        if (assignment is not { } write)
        {
            return IsScalar(UnwrapNullableType(target.Type!));
        }

        writes.Add(exact ? write : write.WithConditionalTarget());
        return true;
    }

    internal static ITupleOperation? ReadStableTupleLocal(ILocalReferenceOperation value)
    {
        var scope = ReadOperationRoot(value);
        IOperation resolved = value;
        while (resolved is ILocalReferenceOperation local
            && ReadLocalInitializer(local, scope) is { } initializer
            && IsStableIndexedAlias(local.Local, scope, requireUnchangedValue: true))
        {
            resolved = initializer.Value;
        }

        return resolved as ITupleOperation;
    }

    internal bool? ExposesTupleComponent(IOperation tuple, ImmutableArray<int> positions,
        ITypeSymbol source, ITypeSymbol target)
    {
        var path = ReadTupleComponentPath((INamedTypeSymbol)tuple.Type!, positions);
        if (ReadSelectorTuplePayloads(tuple, componentPath: path) is not { } payloads)
        {
            return null;
        }

        var compilation = (CSharpCompilation)tuple.SemanticModel!.Compilation;
        return !IsScalar(UnwrapNullableType(target))
            && payloads.Any(leaf => ConvertTuplePayload(leaf, compilation, source, target, 0).ExposesCollection());
    }

    private IEnumerable<TuplePayload>? ReadLocalTupleSnapshot(IOperation read, ILocalReferenceOperation local,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var owner = ReadTupleOwner(local);
        if (local.Local.RefKind != RefKind.None || ReadLocalInitializer(local, owner) is not { } initializer
            || ReadTupleWrites(local.Local, owner, owner, snapshots) is not { } writes)
        {
            return null;
        }

        var initial = ReadTuplePayloads(initializer.Value, [], snapshots);
        var flow = ReadTupleLocalFlow(owner, snapshots);
        return flow is null ? ReadTupleSnapshotWithoutFlow(read, path, initial, writes, snapshots)
            : ReadTupleSnapshot(read, local.Local, path, initial, writes, flow, snapshots);
    }

    private static ImmutableArray<string> ReadTupleComponentPath(INamedTypeSymbol type, ImmutableArray<int> positions)
    {
        var path = ImmutableArray.CreateBuilder<string>();
        ITypeSymbol current = type;
        foreach (var index in positions)
        {
            var field = ((INamedTypeSymbol)current).TupleElements[index];
            path.AddRange(GetTupleFieldPath(field));
            current = field.Type;
        }

        return path.ToImmutable();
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
