using System.Collections.Immutable;
using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Generators.State;

internal sealed class DomainCollectionProtection(DomainStateTypes types)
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
    private const string TupleRest = "Rest";
    private const int TupleRestOrdinal = 7;

    private static readonly ImmutableHashSet<ISymbol> NoReplacedMembers = ImmutableHashSet.Create<ISymbol>(SymbolEqualityComparer.Default);
    private static readonly ImmutableDictionary<ISymbol, ProjectionInput> NoProjectionInputs =
        ImmutableDictionary.Create<ISymbol, ProjectionInput>(SymbolEqualityComparer.Default);
    private static readonly HashSet<BoundConstant> NoExcludedDictionaryKeys = [];
    private static readonly ImmutableArray<string> ReferenceTupleMemberNames =
        ["Item1", "Item2", "Item3", "Item4", "Item5", "Item6", "Item7", "Rest"];

    private static readonly HashSet<string> ImmutableMethodsRetainingElements = new(StringComparer.Ordinal)
    {
        "Add", AddRange, "Insert", "InsertRange", "Enqueue", "Push", "Union", "Sort", Reverse,
        "WithComparer", "WithComparers"
    };

    private static readonly HashSet<string> ImmutableRemovingMethods = new(StringComparer.Ordinal)
    {
        Remove, "RemoveAll", "RemoveAt", RemoveRange, "RemoveWhere", "Except", "Intersect", "Dequeue", "Pop"
    };

    private static readonly HashSet<string> IndexedImmutableUpdates = new(StringComparer.Ordinal)
    {
        "Add", "Push", "Enqueue", "Pop", "Dequeue", SetItem, Replace, GetRange, Slice
    };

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

    private sealed class IndexedMutation(ImmutableArray<IOperation> indices, IOperation value, DomainCollectionProtection analysis,
        bool replacesPreviousValue, long? sequenceIndex)
    {
        public ImmutableArray<IOperation> Indices { get; } = indices;

        public bool ReplacesPreviousValue { get; } = replacesPreviousValue;

        public long? SequenceIndex { get; } = sequenceIndex;

        public IOperation Value { get; } = value;

        public DomainCollectionProtection Analysis { get; } = analysis;
    }

    private sealed class ProjectionSelector(IAnonymousFunctionOperation operation, ImmutableArray<ISymbol> writtenVariables)
    {
        public IAnonymousFunctionOperation Operation { get; } = operation;

        public ImmutableArray<ISymbol> WrittenVariables { get; } = writtenVariables;
    }

    private sealed class DictionaryProjection(IInvocationOperation invocation, bool matchesKeys, HashSet<BoundConstant> excludedKeys,
        List<DictionaryEntry> addedEntries)
    {
        public IInvocationOperation Invocation { get; } = invocation;

        public bool MatchesKeys { get; } = matchesKeys;

        public HashSet<BoundConstant> ExcludedKeys { get; } = excludedKeys;

        public List<DictionaryEntry> AddedEntries { get; } = addedEntries;
    }

    private readonly struct DictionaryEntry(IOperation key, IOperation value, bool replacesEarlierValue = true, bool keyMayBeAbsent = false)
    {
        public IOperation Key { get; } = key;

        public IOperation Value { get; } = value;

        public bool ReplacesEarlierValue { get; } = replacesEarlierValue;

        public bool KeyMayBeAbsent { get; } = keyMayBeAbsent;
    }

    private readonly struct BoundConstant(object? value, ITypeSymbol? type)
    {
        public object? Value { get; } = value;

        public ITypeSymbol? Type { get; } = type;
    }

    private readonly struct TuplePayload(ImmutableArray<string> path, IOperation value, DomainCollectionProtection analysis,
        bool? knownExposure = null, bool nonNull = false, ITypeSymbol? boxedTupleType = null, int boxedTupleDepth = 0)
    {
        public ImmutableArray<string> Path { get; } = path;

        public IOperation Value { get; } = value;

        public DomainCollectionProtection Analysis { get; } = analysis;

        public bool? KnownExposure { get; } = knownExposure;

        public bool NonNull { get; } = nonNull;

        public ITypeSymbol? BoxedTupleType { get; } = boxedTupleType;

        public int BoxedTupleDepth { get; } = boxedTupleDepth;

        public bool ExposesCollection() => KnownExposure ?? (CanContainCollection() && Analysis.ExposesUnprotectedCollection(Value));

        public bool CanContainCollection() => Value.Type is not { } type || !IsScalar(UnwrapNullableType(type));

        public bool IsKnownNonNull() => NonNull || KnownExposure is null && Analysis.IsKnownNonNullTupleValue(Value);

        public bool IsKnownNull() => KnownExposure is null
            && Analysis.ResolveProjectionValue(Value).ConstantValue is { HasValue: true, Value: null };

        public TuplePayload WithPath(ImmutableArray<string> updatedPath)
        {
            var depth = BoxedTupleDepth + updatedPath.Length - Path.Length;
            return new TuplePayload(updatedPath, Value, Analysis, KnownExposure, NonNull, depth >= 0 ? BoxedTupleType : null, depth);
        }

        public TuplePayload WithoutNull() => new(Path, Value, Analysis, KnownExposure, nonNull: true, BoxedTupleType, BoxedTupleDepth);

        public TuplePayload WithBoxedTuple(ITypeSymbol type, int depth) => new(Path, Value, Analysis, KnownExposure, NonNull, type, depth);
    }

    private sealed class TupleSnapshots
    {
        public Dictionary<IOperation, TupleSelectorFlow> Flows { get; } = [];

        public Dictionary<(IOperation Read, ImmutableDictionary<ISymbol, ProjectionInput> Bindings), TuplePayload[]> Payloads { get; } = [];
    }

    private readonly struct TupleWrite(ImmutableArray<string> path, IAssignmentOperation assignment,
        IOperation target, ImmutableArray<string> sourcePath = default, ITypeSymbol? sourceType = null, IMethodSymbol? outputConversion = null)
    {
        public ImmutableArray<string> Path { get; } = path;

        public IAssignmentOperation Assignment { get; } = assignment;

        public IOperation Target { get; } = target;

        public ImmutableArray<string> SourcePath { get; } = sourcePath;

        public ITypeSymbol? SourceType { get; } = sourceType;

        public IMethodSymbol? OutputConversion { get; } = outputConversion;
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
            start.Assignment is IDeconstructionAssignmentOperation && writes.Any(candidate => candidate.Assignment == start.Assignment
                && candidate.Target.Syntax.SpanStart > start.Target.Syntax.SpanStart && leaf.AsSpan().StartsWith(candidate.Path.AsSpan()));

        private IEnumerable<(BasicBlock Block, int Index)> OverwritePositions(TupleWrite candidate, ImmutableArray<string> leaf, bool clearsNull)
        {
            if (candidate.Assignment is ISimpleAssignmentOperation or IDeconstructionAssignmentOperation
                && leaf.AsSpan().StartsWith(candidate.Path.AsSpan()))
            {
                return flow.FindPositions(candidate.Assignment);
            }

            return clearsNull && nonNullCoalesces.Contains(candidate.Assignment) && leaf.AsSpan().SequenceEqual(candidate.Path.AsSpan())
                ? flow.FindPositions(candidate.Assignment.Target) : [];
        }
    }

    private readonly ImmutableDictionary<ISymbol, ProjectionInput> projectedInputs = NoProjectionInputs;
    private readonly ImmutableHashSet<IOperation> activeIndexedAssignments = [];

    private DomainCollectionProtection(DomainStateTypes types, ImmutableDictionary<ISymbol, ProjectionInput> projectedInputs,
        ImmutableHashSet<IOperation> activeIndexedAssignments)
        : this(types)
    {
        this.projectedInputs = projectedInputs;
        this.activeIndexedAssignments = activeIndexedAssignments;
    }

    internal bool ExposesUnprotectedCollection(IOperation operation)
    {
        operation = ResolveSelectorLocal(ResolveConditionalAccess(operation));
        if (operation.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        if (GetKnownTaskResult(operation) is { } result)
        {
            return ExposesUnprotectedCollection(result);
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

    private IEnumerable<TuplePayload>? ReadSelectorTuplePayloads(IOperation read, TupleSnapshots? snapshots = null)
    {
        var (root, path) = ReadTupleMemberPath(read);
        if (ReadReferenceSymbol(root) is not { } symbol)
        {
            return null;
        }

        if (FindEnclosingSelector(root) is not { } selector)
        {
            return root is ILocalReferenceOperation { Local.Type.IsTupleType: true } local
                ? ReadLocalTupleSnapshot(read, local, path, snapshots ?? new TupleSnapshots()) : null;
        }

        snapshots ??= new TupleSnapshots();
        if (ReadSelectorTupleInitializer(root, selector, snapshots) is not { } initializer
            || ReadSelectorTupleWrites(symbol, selector) is not { } writes)
        {
            return null;
        }

        return ReadTupleSelectorFlow(selector, snapshots) is { } selectorFlow
            ? ReadTupleSnapshot(read, path, initializer, writes, selectorFlow, snapshots)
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

    private IEnumerable<TuplePayload> ReadTupleSnapshot(IOperation read, ImmutableArray<string> path, IEnumerable<TuplePayload> initializer,
        List<TupleWrite> writes, TupleSelectorFlow selectorFlow, TupleSnapshots snapshots)
    {
        var key = (read, projectedInputs);
        if (snapshots.Payloads.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var nonNullCoalesces = new HashSet<IAssignmentOperation>(writes.Select(write => write.Assignment).OfType<ICoalesceAssignmentOperation>()
            .Where(write => write.Syntax.Span.End <= read.Syntax.SpanStart && IsKnownNonNullTupleValue(write.Value)));
        var reachability = new TupleReachability(read, writes, selectorFlow, nonNullCoalesces);
        var initialPayloads = reachability.ReachesRead([], write: null)
            ? reachability.RetainReachingPayloads(initializer, write: null) : [];
        var written = writes.Where(write => !activeIndexedAssignments.Contains(write.Assignment)).SelectMany(ReadReachingPayloads);
        var payloads = SelectTuplePath(initialPayloads.Concat(written), path);
        if (!selectorFlow.IsAcyclic)
        {
            return payloads;
        }

        var seen = new HashSet<(string Path, IOperation Value, ImmutableDictionary<ISymbol, ProjectionInput> Bindings, bool? KnownExposure,
            bool NonNull, ITypeSymbol? BoxedTupleType, int BoxedTupleDepth)>();
        var snapshot = payloads.Where(leaf => seen.Add((string.Join(".", leaf.Path), leaf.Value, leaf.Analysis.projectedInputs,
            leaf.KnownExposure, leaf.NonNull, leaf.BoxedTupleType, leaf.BoxedTupleDepth))).ToArray();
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
                && analysis.ReadTupleSnapshot(write.Target, write.Path, initializer, writes, selectorFlow, snapshots).ToArray() is { Length: > 0 } previous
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
        var immediate = writes.FirstOrDefault(write => IsImmediateIndexedReplacement(write.Assignment, read));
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

    private static List<TupleWrite>? ReadSelectorTupleWrites(ISymbol symbol, IAnonymousFunctionOperation selector) =>
        ReadTupleWrites(symbol, selector.Body, selector);

    private static List<TupleWrite>? ReadTupleWrites(ISymbol symbol, IOperation scope, IOperation owner)
    {
        var writes = new List<TupleWrite>();
        foreach (var reference in scope.Descendants()
            .Where(reference => SymbolEqualityComparer.Default.Equals(ReadReferenceSymbol(reference), symbol) && IsSelectorValueMutation(reference)))
        {
            var target = ReadSelectorValueTarget(reference);
            var (root, path) = ReadTupleMemberPath(target);
            if (root != reference || ReadTupleOwner(target) != owner)
            {
                return null;
            }

            if (target.Parent is ISimpleAssignmentOperation or ICoalesceAssignmentOperation)
            {
                writes.Add(new TupleWrite(path, (IAssignmentOperation)target.Parent, target));
            }
            else if (ReadDeconstructionWrite(target, path) is { } deconstruction)
            {
                writes.Add(deconstruction);
            }
            else if (!IsScalar(UnwrapNullableType(target.Type!)))
            {
                return null;
            }
        }

        return writes;
    }

    private static TupleWrite? ReadDeconstructionWrite(IOperation target, ImmutableArray<string> path)
    {
        var positions = new Stack<int>();
        var current = target;
        while (current.Parent is ITupleOperation tuple)
        {
            positions.Push(tuple.Elements.IndexOf(current));
            current = tuple;
        }

        if (current.Parent is not IDeconstructionAssignmentOperation assignment || assignment.Target != current)
        {
            return null;
        }

        var sourceType = assignment.Value.Type;
        var sourcePath = ImmutableArray.CreateBuilder<string>(positions.Count);
        foreach (var index in positions)
        {
            if (sourceType is not INamedTypeSymbol { IsTupleType: true } type || index >= type.TupleElements.Length)
            {
                return ReadUserDeconstructionWrite(assignment, target, path, positions);
            }

            var field = type.TupleElements[index];
            sourcePath.AddRange(GetTupleFieldPath(field));
            sourceType = field.Type;
        }

        return new TupleWrite(path, assignment, target, sourcePath.ToImmutable(), sourceType);
    }

    private static TupleWrite? ReadUserDeconstructionWrite(IDeconstructionAssignmentOperation assignment, IOperation target,
        ImmutableArray<string> path, Stack<int> positions)
    {
        var info = assignment.SemanticModel!.GetDeconstructionInfo((AssignmentExpressionSyntax)assignment.Syntax);
        IEnumerable<(ITypeSymbol? Type, DeconstructionInfo Info)> outputs = [(assignment.Value.Type, info)];
        foreach (var index in positions)
        {
            outputs = outputs.SelectMany(output => output.Info.Nested.AsSpan().ToArray().Skip(index).Take(1)
                .Select(nested => (ReadDeconstructionOutputType(output.Type, output.Info.Method, index), nested)));
        }

        return outputs.Select(output => (TupleWrite?)new TupleWrite(path, assignment, target, sourceType: output.Type,
            outputConversion: output.Info.Conversion.GetValueOrDefault().MethodSymbol)).FirstOrDefault();
    }

    private static ITypeSymbol? ReadDeconstructionOutputType(ITypeSymbol? type, IMethodSymbol? method, int index)
    {
        if (method is not null)
        {
            return method.Parameters[index].Type;
        }

        return ((INamedTypeSymbol)type!).TupleElements[index].Type;
    }

    private static ISymbol? ReadReferenceSymbol(IOperation operation) => operation switch
    {
        ILocalReferenceOperation local => local.Local,
        IParameterReferenceOperation parameter => parameter.Parameter,
        _ => null
    };

    private static (IOperation Root, ImmutableArray<string> Path) ReadTupleMemberPath(IOperation value)
    {
        var fields = new Stack<string>();
        while (value is IFieldReferenceOperation { Instance: { } receiver } reference)
        {
            if (reference.Field.CorrespondingTupleField is { } field)
            {
                foreach (var component in GetTupleFieldPath(field).Reverse())
                {
                    fields.Push(component);
                }
            }
            else if (reference.Field is { Name: TupleRest, ContainingType.IsTupleType: true })
            {
                fields.Push(TupleRest);
            }
            else
            {
                break;
            }

            value = receiver;
        }

        return (value, [.. fields]);
    }

    private IEnumerable<TuplePayload> ReadTuplePayloads(IOperation value, ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        return ReadValueAlternatives(value, ReadProjectionConstant).SelectMany(alternative =>
        {
            var payloads = ExpandTuplePayload(alternative, path, snapshots);
            return value.Type is { IsTupleType: false } && alternative.Type is { IsTupleType: true } boxedType
                ? payloads.Select(leaf => leaf.WithBoxedTuple(boxedType, path.Length)) : payloads;
        });
    }

    private IEnumerable<TuplePayload> ExpandTuplePayload(IOperation value, ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        if (value is ITupleOperation tuple)
        {
            var fields = ((INamedTypeSymbol)tuple.Type!).TupleElements;
            return tuple.Elements.SelectMany((element, index) => ReadTuplePayloads(element, path.AddRange(GetTupleFieldPath(fields[index])), snapshots));
        }

        if (value is IObjectCreationOperation { Type: INamedTypeSymbol { IsTupleType: true } tupleType } creation)
        {
            return ReadTupleConstructionPayloads(creation, tupleType, path, snapshots);
        }

        if (GetTupleConversion(value) is { } conversion && conversion.Type!.IsTupleType)
        {
            return ReadTuplePayloads(conversion.Operand, path, snapshots).Select(leaf => ConvertTuplePayload(leaf,
                (CSharpCompilation)value.SemanticModel!.Compilation, conversion.Operand.Type!, conversion.Type, path.Length));
        }

        var isTupleReference = value is ILocalReferenceOperation { Local.Type.IsTupleType: true }
            or IParameterReferenceOperation { Parameter.Type.IsTupleType: true } or IFieldReferenceOperation { Field.Type.IsTupleType: true };
        if (isTupleReference && ReadSelectorTuplePayloads(value, snapshots) is { } captured)
        {
            return captured.Select(leaf => leaf.WithPath(path.AddRange(leaf.Path)));
        }

        return value.Type is { IsTupleType: true } type
            ? ExpandTupleSource(value, type, path, snapshots) : [new TuplePayload(path, value, this)];
    }

    private IEnumerable<TuplePayload> ExpandTupleSource(IOperation value, ITypeSymbol type, ImmutableArray<string> path,
        TupleSnapshots snapshots)
    {
        if (value is IInvocationOperation invocation && types.IsEnumerableElementOperator(invocation.TargetMethod))
        {
            return ReadSelectedTuplePayloads(invocation, type, path, snapshots);
        }

        return (HasUnprotectedType(type) || types.HasErasedType(type)) && IsOpaqueTupleSource(value)
            ? ReadOpaqueTupleFields(value, type, path) : [new TuplePayload(path, value, this)];
    }

    private IEnumerable<TuplePayload> ReadSelectedTuplePayloads(IInvocationOperation invocation, ITypeSymbol type,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var source = GetArgument(invocation, 0);
        var fallback = ReadEnumerableElementFallback(invocation);
        if (ReadPositionalInputs(source) is { } exact)
        {
            return ReadInputs(SelectEnumerableElementInputs(invocation, exact, fallback));
        }

        var payloads = ReadPossibleTupleInputs(source) is { } possible
            ? ReadInputs(possible) : ReadSequenceTupleFields(invocation, type, path, () => ExposesErasedSequenceTuple(source, type));
        return fallback is null ? payloads : payloads.Concat(ReadTuplePayloads(fallback, path, snapshots));

        IEnumerable<TuplePayload> ReadInputs(IEnumerable<ProjectionInput> inputs)
        {
            var selected = inputs.ToArray();
            return selected.Length == 0 ? ReadTupleFields(invocation, type, path, _ => false)
                : selected.SelectMany(input => new DomainCollectionProtection(types, projectedInputs.SetItems(input.Bindings), activeIndexedAssignments)
                    .ReadTuplePayloads(input.PossibleValue!, path, snapshots));
        }
    }

    private IEnumerable<ProjectionInput>? ReadPossibleTupleInputs(IOperation source)
    {
        if (ReadSequenceInputs(source, requireExact: false) is { } inputs)
        {
            return inputs;
        }

        if (ResolveProjectionValue(source) is not IInvocationOperation invocation)
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (types.IsEnumerableWhere(method) || types.IsEnumerableElementPreserving(method))
        {
            return ReadPossibleTupleInputs(GetArgument(invocation, 0));
        }

        if (method.Name == nameof(Enumerable.Select) && types.IsEnumerableProjection(method)
            && ReadProjectionSelector(GetArgument(invocation, 1)) is { } selector)
        {
            var projected = BindProjection(selector, CreateProjectionInput(GetArgument(invocation, 0)));
            return projected.ReadProjectionValues(selector).Select(projected.CreateExactProjectionInput);
        }

        return null;
    }

    private IEnumerable<TuplePayload> ReadSequenceTupleFields(IOperation value, ITypeSymbol type, ImmutableArray<string> path, Func<bool> exposesErased)
    {
        var erased = new Lazy<bool>(exposesErased);
        return ReadTupleFields(value, type, path, fieldType => HasUnprotectedType(fieldType) || types.HasErasedType(fieldType) && erased.Value);
    }

    private bool ExposesErasedSequenceTuple(IOperation source, ITypeSymbol type)
    {
        return ExposesCopiedElements(source) && (!HasUnprotectedType(type)
            || ResolveProjectionValue(source) is not (IParameterReferenceOperation or IFieldReferenceOperation or ILocalReferenceOperation));
    }

    private bool IsOpaqueTupleSource(IOperation value) => value switch
    {
        IInvocationOperation invocation => GetKnownTaskResult(invocation) is null && ExposesKnownInvocation(invocation) is null,
        IParameterReferenceOperation parameter => !projectedInputs.ContainsKey(parameter.Parameter),
        ILocalReferenceOperation or IFieldReferenceOperation { Field.CorrespondingTupleField: null } => true,
        _ => false
    };

    private IEnumerable<TuplePayload> ReadOpaqueTupleFields(IOperation value, ITypeSymbol type, ImmutableArray<string> path)
    {
        var exposesErasedPayload = value is IInvocationOperation invocation && ExposesErasedPayload(type, invocation.Arguments);
        return ReadTupleFields(value, type, path, fieldType => HasUnprotectedType(fieldType) || exposesErasedPayload && types.HasErasedType(fieldType));
    }

    private IEnumerable<TuplePayload> ReadTupleFields(IOperation value, ITypeSymbol type, ImmutableArray<string> path,
        Func<ITypeSymbol, bool> exposes)
    {
        if (type.IsTupleType)
        {
            return ((INamedTypeSymbol)type).TupleElements.SelectMany(field =>
                ReadTupleFields(value, field.Type, path.AddRange(GetTupleFieldPath(field)), exposes));
        }

        return [new TuplePayload(path, value, this, exposes(type))];
    }

    private static TuplePayload ConvertTuplePayload(TuplePayload leaf, CSharpCompilation compilation, ITypeSymbol source, ITypeSymbol target,
        int depth)
    {
        while (depth < leaf.Path.Length && source.IsTupleType && target.IsTupleType)
        {
            var name = leaf.Path[depth];
            source = ReadTuplePathComponentType((INamedTypeSymbol)source, name);
            target = ReadTuplePathComponentType((INamedTypeSymbol)target, name);
            depth++;
        }

        var conversion = compilation.ClassifyConversion(source, target);
        if (!conversion.IsUserDefined)
        {
            return source.IsTupleType && conversion.IsBoxing ? leaf.WithBoxedTuple(source, depth) : leaf;
        }

        var exposes = !IsScalar(UnwrapNullableType(target)) && (leaf.KnownExposure is { } previous
            ? previous || leaf.Analysis.ExposesUnprotectedProjection(source, target, conversion.MethodSymbol)
            : leaf.Analysis.ExposesConvertedValue(leaf.Value, target, conversion.MethodSymbol));
        return new TuplePayload(leaf.Path.RemoveRange(depth, leaf.Path.Length - depth), leaf.Value, leaf.Analysis, exposes);
    }

    private ITypeSymbol GetTupleProjectionType(IFieldReferenceOperation field)
    {
        var name = GetTupleFieldName(field.Field);
        var target = field.Field.Type;
        var receiver = ResolveProjectionSource(field.Instance!);
        var compilation = field.SemanticModel!.Compilation;

        while (GetTupleConversion(receiver) is { } conversion)
        {
            var tuple = (INamedTypeSymbol)conversion.Operand.Type!;
            var source = tuple.TupleElements.First(element => GetTupleFieldName(element) == name).Type;
            if (compilation.ClassifyCommonConversion(source, target).IsUserDefined)
            {
                return target;
            }

            receiver = ResolveProjectionSource(conversion.Operand);
            target = source;
        }

        return target;
    }

    private IOperation? ReadTupleElement(IFieldReferenceOperation reference)
    {
        var field = reference.Field;
        if (reference.Instance is not { } instance || field.CorrespondingTupleField is not { } tupleField)
        {
            return null;
        }

        var tuple = UnwrapTupleConversions(instance);
        if (tuple is IObjectCreationOperation creation && ReadTupleInitializerElement(creation, tupleField.Name) is { } replacement)
        {
            return replacement;
        }

        var elements = ReadTupleElements(tuple);
        if (elements.IsDefaultOrEmpty)
        {
            return null;
        }

        var fields = field.ContainingType.TupleElements;
        var count = Math.Min(fields.Length, elements.Length);
        for (var position = 0; position < count; position++)
        {
            var candidate = fields[position].CorrespondingTupleField!;
            if (candidate.Name == tupleField.Name)
            {
                return elements[position];
            }
        }

        return null;
    }

    private static IOperation? ReadTupleInitializerElement(IObjectCreationOperation creation, string name)
    {
        return creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>().LastOrDefault(assignment =>
            assignment.Target is IFieldReferenceOperation target && GetTupleFieldName(target.Field) == name)?.Value;
    }

    private IEnumerable<TuplePayload> ReadTupleConstructionPayloads(IObjectCreationOperation creation, INamedTypeSymbol tupleType,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var leading = tupleType.TupleElements.Take(TupleRestOrdinal).SelectMany((field, ordinal) =>
            ReadTupleConstructionField(creation, GetTupleFieldName(field), ordinal, path, snapshots));
        var rest = ReadTupleInitializerElement(creation, TupleRest) ?? FindArgumentValue(creation.Arguments, TupleRestOrdinal);
        return rest is null ? leading : leading.Concat(ReadTuplePayloads(rest, path.Add(TupleRest), snapshots));
    }

    private IEnumerable<TuplePayload> ReadTupleConstructionField(IObjectCreationOperation creation, string name, int ordinal,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var value = ReadTupleInitializerElement(creation, name) ?? FindArgumentValue(creation.Arguments, ordinal);
        return value is null ? [] : ReadTuplePayloads(value, path.Add(name), snapshots);
    }

    private ImmutableArray<IOperation> ReadTupleElements(IOperation value)
    {
        return UnwrapTupleConversions(value) switch
        {
            ITupleOperation tuple => tuple.Elements,
            IObjectCreationOperation { Type: INamedTypeSymbol { IsTupleType: true } } creation =>
                ReadTupleConstructorElements(creation),
            IFieldReferenceOperation reference when ReadTupleElement(reference) is { } element => ReadTupleElements(element),
            _ => default
        };
    }

    private IOperation UnwrapTupleConversions(IOperation value)
    {
        value = ResolveProjectionSource(value);
        while (GetTupleConversion(value) is { } conversion)
        {
            value = ResolveProjectionSource(conversion.Operand);
        }

        return value;
    }

    private static IConversionOperation? GetTupleConversion(IOperation value)
    {
        return value is IConversionOperation { OperatorMethod: null, Operand.Type.IsTupleType: true } conversion
            ? conversion
            : null;
    }

    private static ImmutableArray<string> GetTupleFieldPath(IFieldSymbol field)
    {
        var name = GetTupleFieldName(field);
        var index = int.Parse(name.Substring("Item".Length), CultureInfo.InvariantCulture) - 1;
        var item = "Item" + (index % TupleRestOrdinal + 1).ToString(CultureInfo.InvariantCulture);
        return [.. Enumerable.Repeat(TupleRest, index / TupleRestOrdinal), item];
    }

    private static ITypeSymbol ReadTuplePathComponentType(INamedTypeSymbol tuple, string name) =>
        name == TupleRest ? tuple.TypeArguments[TupleRestOrdinal]
            : tuple.TupleElements.First(field => GetTupleFieldName(field) == name).Type;

    private static string GetTupleFieldName(IFieldSymbol field)
    {
        return (field.CorrespondingTupleField ?? field).Name;
    }

    private ImmutableArray<IOperation> ReadTupleConstructorElements(IObjectCreationOperation creation)
    {
        var arguments = creation.Arguments.OrderBy(argument => argument.Parameter!.Ordinal)
            .Select(argument => argument.Value).ToImmutableArray();
        if (arguments.Length != 8)
        {
            return arguments;
        }

        var rest = ReadTupleElements(arguments[7]);
        var first = arguments.RemoveAt(7);
        return rest.IsDefault ? first : first.AddRange(rest);
    }

    private bool ExposesProperty(IPropertyReferenceOperation property)
    {
        var values = ReadKnownPropertyValues(property).ToArray();
        if (values.Length != 0)
        {
            return values.Any(ExposesUnprotectedCollection);
        }

        if ((ExposesIndexedProperty(property) ?? ExposesIndexedPairMember(property, filterType: null)) is { } indexed)
        {
            return indexed;
        }

        if (IsMemorySpan(property))
        {
            return types.ContainsMutableCollection(property.Type!) || ExposesCopiedElements(property.Instance!);
        }

        return ExposesProjectedDictionaryView(property)
            ?? (!types.IsDefaultComparer(property.Property) && HasUnprotectedType(property.Type));
    }

    private bool? ExposesIndexedProperty(IPropertyReferenceOperation property)
    {
        if (!property.Property.IsIndexer || property.Arguments.Length != 1)
        {
            return null;
        }

        var type = property.Property.ContainingType;
        if (types.IsMemoryView(type) || IsListIndexer(property.Property))
        {
            return ExposesPositionalElement(property);
        }

        var receiver = ResolveProjectionSource(property.Instance!);
        var index = property.Arguments[0].Value;
        if (IsDictionaryType(type) && ReadDictionaryEntries(receiver) is { } known)
        {
            return ExposesDictionaryValue(known.Entries, known.DefaultComparer, index);
        }

        return ExposesProjectedDictionary(receiver, keys: false, selectedKey: index);
    }

    private IEnumerable<IOperation> ReadKnownPropertyValues(IPropertyReferenceOperation property)
    {
        if (property.Instance is { } receiver && IsPositionalRecordProperty(property.Property))
        {
            return ReadRecordMember(receiver, property.Property);
        }

        IOperation? value;
        if (property.Instance is not null && types.IsKeyValuePair(property.Property.ContainingType))
        {
            value = ReadKeyValuePairMember(property);
        }
        else
        {
            value = ReadAnonymousProperty(property) ?? ReadReferenceTupleMember(property);
        }

        return value is null ? [] : [value];
    }

    private IOperation? ReadAnonymousProperty(IPropertyReferenceOperation property)
    {
        return property.Instance is { } receiver && property.Property.ContainingType.IsAnonymousType
            ? ReadAnonymousMember(receiver, property.Property)
            : null;
    }

    private IOperation? ReadAnonymousMember(IOperation receiver, IPropertySymbol member)
    {
        return ResolveProjectionSource(receiver) switch
        {
            IAnonymousObjectCreationOperation creation => ReadAssignedProperty(creation.Initializers, member),
            IWithOperation copy => ReadAssignedProperty(copy.Initializer.Initializers, member)
                ?? ReadAnonymousMember(copy.Operand, member),
            IPropertyReferenceOperation property when ReadAnonymousProperty(property) is { } value =>
                ReadAnonymousMember(value, member),
            _ => null
        };
    }

    private bool ExposesAnonymousInitializer(IAnonymousObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        return creation.Initializers.OfType<ISimpleAssignmentOperation>().Any(assignment =>
            IsRetainedInitializerMember(assignment.Target, replaced) && ExposesUnprotectedCollection(assignment.Value));
    }

    private static bool IsPositionalRecordProperty(IPropertySymbol property)
    {
        return property.ContainingType.IsRecord
            && property.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is ParameterSyntax);
    }

    private IEnumerable<IOperation> ReadRecordMember(IOperation receiver, IPropertySymbol member)
    {
        receiver = ResolveProjectionSource(receiver);
        if (receiver is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadRecordMember(conversion.Operand, member);
        }

        if (!HasRecordDeclaringType(receiver.Type, member.ContainingType))
        {
            return [];
        }

        return receiver switch
        {
            IObjectCreationOperation creation => ReadCreatedRecordMember(creation, member),
            IWithOperation copy => ReadAssignedProperty(copy.Initializer.Initializers, member) is { } assigned
                ? [assigned] : ReadRecordMember(copy.Operand, member),
            IPropertyReferenceOperation { Instance: { } instance } property when IsPositionalRecordProperty(property.Property) =>
                ReadRecordMember(instance, property.Property).SelectMany(value => ReadRecordMember(value, member)),
            _ => []
        };
    }

    private static IEnumerable<IOperation> ReadCreatedRecordMember(IObjectCreationOperation creation, IPropertySymbol member)
    {
        if (creation.Initializer is { } initializer && ReadAssignedProperty(initializer.Initializers, member) is { } assigned)
        {
            return [assigned];
        }

        var constants = ReadArgumentConstants(creation.Arguments);
        return creation.Arguments.Where(argument => GetPositionalProperties(argument, constants).Any(property => SameProperty(property, member)))
            .Select(argument => argument.Value);
    }

    private static bool HasRecordDeclaringType(ITypeSymbol? receiverType, INamedTypeSymbol declaringType)
    {
        for (var type = receiverType; type is not null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, declaringType))
            {
                return true;
            }
        }

        return false;
    }

    private static IOperation? ReadAssignedProperty(ImmutableArray<IOperation> initializers, IPropertySymbol property)
    {
        return initializers.OfType<ISimpleAssignmentOperation>().LastOrDefault(assignment =>
            assignment.Target is IPropertyReferenceOperation reference && SameProperty(reference.Property, property))?.Value;
    }

    private static bool SameProperty(IPropertySymbol left, IPropertySymbol right)
    {
        return SymbolEqualityComparer.Default.Equals(left.OriginalDefinition, right.OriginalDefinition);
    }

    private IOperation? ReadKeyValuePairMember(IPropertyReferenceOperation property)
    {
        var ordinal = property.Property.Name == "Key" ? 0 : 1;
        return FindArgumentValue(ReadKeyValuePairArguments(property.Instance!), ordinal);
    }

    private bool? ExposesIndexedPairMember(IPropertyReferenceOperation property, ITypeSymbol? filterType)
    {
        if (property.Instance is null || !types.IsKeyValuePair(property.Property.ContainingType))
        {
            return null;
        }

        var access = ResolveSelectorLocal(ResolveProjectionValue(property.Instance));
        return ReadIndexedAccess(access) is { } cell ? CheckKnownIndexedValues(access, cell, ExposesMember) : null;

        bool ExposesMember(DomainCollectionProtection analysis, IOperation value)
        {
            var ordinal = property.Property.Name == "Key" ? 0 : 1;
            var member = FindArgumentValue(analysis.ReadKeyValuePairArguments(value), ordinal);
            return member is null ? HasUnprotectedType(property.Type)
                && (filterType is null || ReadTypeFilterMatch(property, filterType) != false)
                : analysis.ExposesIndexedValue(member, filterType);
        }
    }

    private ImmutableArray<IArgumentOperation> ReadKeyValuePairArguments(IOperation receiver)
    {
        return ResolveProjectionSource(receiver) switch
        {
            IObjectCreationOperation creation when types.IsKeyValuePair(creation.Type!) =>
                creation.Arguments,
            IInvocationOperation invocation when types.IsKeyValuePairFactory(invocation.TargetMethod) =>
                invocation.Arguments,
            IConversionOperation { OperatorMethod: null } conversion => ReadKeyValuePairArguments(conversion.Operand),
            IPropertyReferenceOperation { Property.Name: "Value", Property.ContainingType.OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable =>
                ReadKeyValuePairArguments(nullable.Instance!),
            IPropertyReferenceOperation property when types.IsKeyValuePair(property.Property.ContainingType)
                && ReadKeyValuePairMember(property) is { } member => ReadKeyValuePairArguments(member),
            _ => []
        };
    }

    private IOperation? ReadReferenceTupleMember(IPropertyReferenceOperation property)
    {
        if (property.Instance is not { } receiver || !types.IsReferenceTuple(property.Property.ContainingType))
        {
            return null;
        }

        var ordinal = ReferenceTupleMemberNames.IndexOf(property.Property.Name);
        return ReadReferenceTupleArgument(receiver, ordinal);
    }

    private IOperation? ReadReferenceTupleArgument(IOperation receiver, int ordinal)
    {
        receiver = ResolveProjectionSource(receiver);
        if (ordinal == 0 && receiver is IPropertyReferenceOperation { Property.Name: "Rest", Instance: { } outer } rest
            && types.IsReferenceTuple(rest.Property.ContainingType)
            && ResolveProjectionSource(outer) is IInvocationOperation { Arguments.Length: 8 } factory
            && types.IsReferenceTupleFactory(factory.TargetMethod))
        {
            return GetArgument(factory, 7);
        }

        return receiver switch
        {
            IObjectCreationOperation { Type: { } type } creation when types.IsReferenceTuple(type) =>
                FindArgumentValue(creation.Arguments, ordinal),
            IInvocationOperation invocation when types.IsReferenceTupleFactory(invocation.TargetMethod) =>
                FindArgumentValue(invocation.Arguments, ordinal),
            IConversionOperation { OperatorMethod: null } conversion => ReadReferenceTupleArgument(conversion.Operand, ordinal),
            IPropertyReferenceOperation property when ReadReferenceTupleMember(property) is { } value =>
                ReadReferenceTupleArgument(value, ordinal),
            _ => null
        };
    }

    private static IOperation? FindArgumentValue(ImmutableArray<IArgumentOperation> arguments, int ordinal)
    {
        return arguments.FirstOrDefault(argument => argument.Parameter!.Ordinal == ordinal)?.Value;
    }

    private bool IsDictionaryType(INamedTypeSymbol type)
    {
        return type.Arity == 2 && (IsMutableDictionary(type) || types.IsReadOnlyWrapper(type)
            || types.IsProtectedCollectionType(type) || types.IsReadOnlyCollectionInterface(type));
    }

    private bool IsMutableDictionary(INamedTypeSymbol type)
    {
        return type.Name is "Dictionary" or "SortedDictionary" or "SortedList" or "ConcurrentDictionary"
            && types.RetainsConstructorElements(type);
    }

    private bool ExposesDictionaryValue(
        List<DictionaryEntry> entries, bool defaultComparer, IOperation key)
    {
        if (!defaultComparer || ReadConstantKey(ResolveProjectionValue(key)) is not { } requested)
        {
            return entries.Any(entry => ExposesUnprotectedCollection(entry.Value));
        }

        for (var position = entries.Count - 1; position >= 0; position--)
        {
            var entry = entries[position];
            if (ReadConstantKey(ResolveProjectionValue(entry.Key)) is not { } candidate)
            {
                if (ExposesUnprotectedCollection(entry.Value))
                {
                    return true;
                }

                continue;
            }

            if (!SymbolEqualityComparer.Default.Equals(candidate.Type, requested.Type) || !Equals(candidate.Value, requested.Value))
            {
                continue;
            }

            var exposes = ExposesUnprotectedCollection(entry.Value);
            if (exposes || entry.ReplacesEarlierValue)
            {
                return exposes;
            }
        }

        return false;
    }

    private static (ITypeSymbol Type, object Value)? ReadConstantKey(IOperation key)
    {
        while (key is IConversionOperation { OperatorMethod: null, Type.SpecialType: SpecialType.System_Object } conversion)
        {
            key = conversion.Operand;
        }

        return key.Type is { } type && key.ConstantValue is { HasValue: true, Value: { } value }
            ? (type, value)
            : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryEntries(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadDictionaryEntries(conversion.Operand);
        }

        if (source.Type is not INamedTypeSymbol type || !IsDictionaryType(type))
        {
            return null;
        }

        if (source is IObjectCreationOperation creation)
        {
            return types.IsReadOnlyWrapper(type)
                ? ReadDictionaryEntries(creation.Arguments[0].Value)
                : ReadDictionaryInitializer(creation, type);
        }

        if (source is IInvocationOperation invocation)
        {
            return ReadDictionaryInvocationEntries(invocation, type);
        }

        return types.IsImmutableCollectionType(type) && IsFrameworkEmpty(source, type)
            ? ([], type.Name == "ImmutableDictionary") : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryInvocationEntries(
        IInvocationOperation invocation, INamedTypeSymbol type)
    {
        if (types.IsImmutableCollectionCopy(invocation.TargetMethod)
            && ReadDictionaryCopySource(GetArgument(invocation, 0), out var keysKnown) is { } entries)
        {
            return (entries, keysKnown && UsesDefaultKeyEquality(invocation));
        }

        if (!types.IsImmutableCollectionType(type))
        {
            return null;
        }

        if (ReadBuilderSource(invocation) is { } original)
        {
            return ReadDictionaryEntries(original);
        }

        return invocation.Instance is { } instance && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, type)
            ? ReadDictionaryUpdate(invocation, instance) : null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryUpdate(
        IInvocationOperation invocation, IOperation instance)
    {
        if (invocation.TargetMethod.Name == "Clear")
        {
            var defaultComparer = ReadDictionaryEntries(instance)?.DefaultComparer == true
                || ReadDictionaryProjection(instance)?.MatchesKeys == true;
            return ([], defaultComparer);
        }

        if (invocation.TargetMethod.Name is "Add" or SetItem && invocation.Arguments.Length == 2
            && ReadDictionaryEntries(instance) is { } known)
        {
            var singleUpdate = ReadDictionaryReplacementCandidates(invocation,
                [new DictionaryEntry(GetArgument(invocation, 0), GetArgument(invocation, 1))], known.DefaultComparer, known.Entries);
            ApplyDictionaryUpdates(known.Entries, singleUpdate,
                add: invocation.TargetMethod.Name == "Add", known.DefaultComparer);
            return known;
        }

        if (invocation.TargetMethod.Name is AddRange or SetItems && invocation.Arguments.Length == 1
            && ReadDictionaryEntries(instance) is { } originalEntries
            && ReadDictionaryCopySource(invocation.Arguments[0].Value, out var updateKeysKnown) is { } updates)
        {
            var replacements = ReadDictionaryReplacementCandidates(invocation, updates, originalEntries.DefaultComparer, originalEntries.Entries);
            ApplyDictionaryUpdates(originalEntries.Entries, replacements,
                add: invocation.TargetMethod.Name == AddRange, originalEntries.DefaultComparer);
            return (originalEntries.Entries, originalEntries.DefaultComparer && updateKeysKnown);
        }

        if (invocation.TargetMethod.Name == "WithComparers")
        {
            return ReadDictionaryComparerUpdate(invocation, instance);
        }

        if (invocation.TargetMethod.Name is Remove or RemoveRange && ReadDictionaryEntries(instance) is { } beforeRemoval)
        {
            RemoveKnownDictionaryKeys(invocation, beforeRemoval.Entries, beforeRemoval.DefaultComparer);
            return beforeRemoval;
        }

        return null;
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryComparerUpdate(IInvocationOperation invocation,
        IOperation instance)
    {
        var defaultComparer = invocation.TargetMethod.ContainingType.Name == "ImmutableDictionary" && UsesDefaultKeyEquality(invocation);
        if (defaultComparer && ReadDictionaryEntries(instance) is { DefaultComparer: true } known)
        {
            return known;
        }

        return ReadDictionaryCopySource(instance, out var keysKnown) is { } entries ? (entries, keysKnown && defaultComparer) : null;
    }

    private List<DictionaryEntry> ReadDictionaryReplacementCandidates(IInvocationOperation update, List<DictionaryEntry> entries,
        bool matchesKeys, List<DictionaryEntry>? existing = null)
    {
        if (update.TargetMethod.Name is not (SetItem or SetItems))
        {
            return entries;
        }

        var customComparer = MayRetainDictionaryValue(update.Instance!);
        var valueType = UnwrapNullableType(update.TargetMethod.ContainingType.TypeArguments[1]);
        var usesTypedEquality = types.UsesTypedValueEquality(valueType);
        var earlier = existing is null ? [] : ReadRetainedDictionaryEntries(existing, matchesKeys).ToList();
        var replacements = new List<DictionaryEntry>(entries.Count);
        foreach (var entry in entries)
        {
            var retain = customComparer || (ReadBoundConstant(entry.Value, ReadProjectionConstant) is not { Value: null }
                && (usesTypedEquality || EarlierDictionaryValueMayCompareEqual(earlier, entry.Key, matchesKeys)
                    || (existing is null && ProjectedDictionaryValueMayCompareEqual(update.Instance!, entry.Key, matchesKeys))));
            replacements.Add(retain ? new DictionaryEntry(entry.Key, entry.Value, replacesEarlierValue: false, entry.KeyMayBeAbsent) : entry);
            earlier.Add(entry);
        }

        return replacements;
    }

    private bool EarlierDictionaryValueMayCompareEqual(IEnumerable<DictionaryEntry> earlier, IOperation key, bool matchesKeys,
        HashSet<BoundConstant>? removed = null)
    {
        var requested = matchesKeys ? ReadBoundConstant(key, ReadProjectionConstant) : null;
        return earlier.Any(entry => HasOverriddenValueEquality(entry.Value)
            && MatchesEarlierDictionaryKey(entry.Key, requested, removed ?? NoExcludedDictionaryKeys));
    }

    private bool MatchesEarlierDictionaryKey(IOperation key, BoundConstant? requested, HashSet<BoundConstant> removed)
    {
        return ReadBoundConstant(key, ReadProjectionConstant) is not { } previous
            || (!removed.Contains(previous) && (requested is null || requested.Value.Equals(previous)));
    }

    private bool HasOverriddenValueEquality(IOperation value)
    {
        return ReadValueAlternatives(value, ReadProjectionConstant).Any(candidate =>
            HasOverriddenValueEquality(ResolveProjectionValue(candidate).Type as INamedTypeSymbol));
    }

    private static bool HasOverriddenValueEquality(INamedTypeSymbol? type)
    {
        for (var current = type; current is { SpecialType: SpecialType.None }; current = current.BaseType)
        {
            if (current.GetMembers(nameof(Equals)).OfType<IMethodSymbol>().Any(OverridesObjectEquals))
            {
                return true;
            }
        }

        return false;
    }

    private static bool OverridesObjectEquals(IMethodSymbol method)
    {
        while (method.OverriddenMethod is { } overridden)
        {
            method = overridden;
        }

        return method.ContainingType.SpecialType == SpecialType.System_Object;
    }

    private bool MayRetainDictionaryValue(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source is not IInvocationOperation invocation)
        {
            return !IsFrameworkEmpty(source, (INamedTypeSymbol)source.Type!);
        }

        if (invocation.Arguments.FirstOrDefault(argument => argument.Parameter!.Name == "valueComparer") is { } comparer)
        {
            return !UsesDefaultComparer(comparer.Value);
        }

        if (ReadBuilderSource(invocation) is { } original)
        {
            return MayRetainDictionaryValue(original);
        }

        return invocation.Instance is { } previous && types.IsImmutableCollectionType(invocation.TargetMethod.ContainingType)
            ? MayRetainDictionaryValue(previous)
            : !types.IsDictionaryProjection(invocation.TargetMethod) && !types.IsImmutableCollectionCopy(invocation.TargetMethod);
    }

    private void ApplyDictionaryUpdates(List<DictionaryEntry> entries,
        List<DictionaryEntry> updates, bool add, bool defaultComparer)
    {
        if (!add)
        {
            entries.AddRange(updates);
            return;
        }

        if (defaultComparer)
        {
            var keys = new HashSet<BoundConstant>(entries.Where(entry => !entry.KeyMayBeAbsent)
                .Select(entry => ReadBoundConstant(entry.Key, ReadProjectionConstant))
                .OfType<BoundConstant>());
            RemoveShadowedDictionaryEntries(updates, keys);
        }

        var position = entries.FindLastIndex(entry => entry.KeyMayBeAbsent) + 1;
        if (position != 0)
        {
            updates = [.. updates.Select(entry => new DictionaryEntry(entry.Key, entry.Value, replacesEarlierValue: false, entry.KeyMayBeAbsent))];
        }

        updates.Reverse();
        entries.InsertRange(position, updates);
    }

    private void RemoveShadowedDictionaryEntries(List<DictionaryEntry> entries, HashSet<BoundConstant> existingKeys)
    {
        entries.RemoveAll(entry => ReadBoundConstant(entry.Key, ReadProjectionConstant) is { } key && existingKeys.Contains(key));
    }

    private void RemoveKnownDictionaryKeys(IInvocationOperation invocation, List<DictionaryEntry> entries,
        bool defaultComparer)
    {
        var (keys, complete) = ReadRemovedDictionaryKeys(invocation);
        if (defaultComparer)
        {
            RemoveShadowedDictionaryEntries(entries, keys);
        }

        if (!complete || (!defaultComparer && keys.Count != 0))
        {
            MarkPotentialDictionaryRemovals(entries);
        }
    }

    private static void MarkPotentialDictionaryRemovals(List<DictionaryEntry> entries)
    {
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            entries[index] = new DictionaryEntry(entry.Key, entry.Value, entry.ReplacesEarlierValue, keyMayBeAbsent: true);
        }
    }

    private (HashSet<BoundConstant> Keys, bool Complete) ReadRemovedDictionaryKeys(IInvocationOperation invocation)
    {
        var argument = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == Remove)
        {
            return ReadBoundConstant(argument, ReadProjectionConstant) is { } key ? ([key], true) : ([], false);
        }

        if (ReadIndexedSequenceSnapshot(argument) is not { TracksContents: true } snapshot)
        {
            return ([], false);
        }

        var keys = snapshot.Elements.Select((element, index) => ReadGuaranteedIndexedConstant(index, element, snapshot.Stages)).ToArray();
        return (new HashSet<BoundConstant>(keys.OfType<BoundConstant>()), keys.All(key => key.HasValue));
    }

    private (List<IOperation> Elements, ImmutableArray<IndexedMutation>[] Stages, bool TracksContents)? ReadIndexedSequenceSnapshot(
        IOperation argument, bool afterReturn = false)
    {
        var receiver = ResolveIndexedReceiver(argument);
        if (ReadListElements(receiver) is not { } elements)
        {
            return null;
        }

        if (receiver is not IParameterReferenceOperation parameter)
        {
            return (elements, [], true);
        }

        var read = UnwrapPreservingConversions(argument);
        var operation = FindEnclosingSelector(read)!;
        var sequenceRead = afterReturn ? null : read;
        var tracksContents = !HasUntrackedIndexedReceiverUse(parameter.Parameter, operation, sequenceRead);
        var selector = ReadProjectionSelector(operation.Parent!)!;
        var input = projectedInputs[parameter.Parameter];
        var current = CarryIndexedMutations(selector, parameter.Parameter, input, [read], sequenceRead);
        var stages = current.IndexedMutations.Reverse().Concat(ReadIndexedReceiverInputs(input.Value!)
            .SelectMany(previous => previous.IndexedMutations.Reverse())).ToArray();
        return (elements, stages, tracksContents);
    }

    private BoundConstant? ReadGuaranteedIndexedConstant(int index, IOperation element, ImmutableArray<IndexedMutation>[] stages)
    {
        var alternatives = ReadIndexedElementAlternatives(index, element, stages)
            .Select(candidate => ReadBoundConstant(candidate.Value, candidate.Analysis.ReadProjectionConstant)).Distinct().Take(2).ToArray();
        return alternatives.Length == 1 ? alternatives[0] : null;
    }

    private IEnumerable<(IOperation Value, DomainCollectionProtection Analysis)> ReadIndexedElementAlternatives(int index, IOperation element,
        ImmutableArray<IndexedMutation>[] stages)
    {
        foreach (var stage in stages)
        {
            var writes = stage.Where(write => write.SequenceIndex is null || write.SequenceIndex == index).ToArray();
            foreach (var write in writes)
            {
                yield return (write.Value, write.Analysis);
            }

            if (writes.Any(write => write.SequenceIndex == index && write.ReplacesPreviousValue))
            {
                yield break;
            }
        }

        yield return (element, this);
    }

    private (List<DictionaryEntry> Entries, bool DefaultComparer)? ReadDictionaryInitializer(
        IObjectCreationOperation creation, INamedTypeSymbol type)
    {
        var source = creation.Arguments.FirstOrDefault(argument => types.IsCollection(argument.Parameter!.Type));
        var keysKnown = true;
        var entries = source is null ? [] : ReadDictionaryCopySource(source.Value, out keysKnown);
        if (entries is null)
        {
            return null;
        }

        if (creation.Initializer is { } initializer)
        {
            foreach (var item in initializer.Initializers)
            {
                switch (item)
                {
                    case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Arguments.Length: 1 } target } assignment:
                        entries.Add(new DictionaryEntry(target.Arguments[0].Value, assignment.Value));
                        break;
                    case IInvocationOperation addition
                        when SymbolEqualityComparer.Default.Equals(addition.TargetMethod.ContainingType, type):
                        entries.Add(new DictionaryEntry(GetArgument(addition, 0), GetArgument(addition, 1)));
                        break;
                    default:
                        return null;
                }
            }
        }

        var defaultComparer = keysKnown && type.Name == "Dictionary"
            && creation.Arguments.All(argument => argument == source || argument.Parameter!.Type.SpecialType == SpecialType.System_Int32);
        return (entries, defaultComparer);
    }

    private List<DictionaryEntry>? ReadDictionaryCopySource(IOperation source, out bool keysKnown)
    {
        keysKnown = true;
        if (ReadDictionaryEntries(source) is { } dictionary)
        {
            if (dictionary.Entries.Count <= 1)
            {
                keysKnown = dictionary.Entries.All(entry => !entry.KeyMayBeAbsent);
                return dictionary.Entries;
            }

            if (dictionary.DefaultComparer)
            {
                var candidates = ReadRetainedDictionaryEntries(dictionary.Entries, defaultComparer: true).Reverse().ToList();
                keysKnown = candidates.All(entry => entry.ReplacesEarlierValue && !entry.KeyMayBeAbsent);
                return candidates;
            }

            var retained = ReadCaseInsensitiveDictionaryEntries(source, dictionary.Entries);
            keysKnown = retained is not null;
            return retained ?? dictionary.Entries;
        }

        return ReadDictionaryPairEntries(source, out keysKnown);
    }

    private List<DictionaryEntry>? ReadDictionaryPairEntries(IOperation source, out bool keysKnown)
    {
        keysKnown = true;
        if (ReadIndexedSequenceSnapshot(source) is not { } snapshot)
        {
            return null;
        }

        keysKnown = snapshot.TracksContents;
        var entries = new List<DictionaryEntry>();
        for (var index = 0; index < snapshot.Elements.Count; index++)
        {
            var alternatives = ReadIndexedElementAlternatives(index, snapshot.Elements[index], snapshot.Stages).ToArray();
            keysKnown &= alternatives.Length == 1;
            foreach (var (value, analysis) in alternatives)
            {
                var arguments = analysis.ReadKeyValuePairArguments(value);
                if (arguments.Length != 2)
                {
                    keysKnown = false;
                    continue;
                }

                entries.Add(new DictionaryEntry(analysis.ResolveProjectionValue(FindArgumentValue(arguments, 0)!),
                    analysis.ResolveProjectionValue(FindArgumentValue(arguments, 1)!)));
            }
        }

        return keysKnown || entries.Count != 0 ? entries : null;
    }

    private List<DictionaryEntry>? ReadCaseInsensitiveDictionaryEntries(
        IOperation source, List<DictionaryEntry> entries)
    {
        if (ResolveProjectionValue(source) is not IObjectCreationOperation creation || creation.Arguments.Length != 1
            || ResolveProjectionValue(creation.Arguments[0].Value) is not IPropertyReferenceOperation property
            || !types.IsOrdinalIgnoreCaseComparer(property.Property))
        {
            return null;
        }

        var positions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var retained = new List<DictionaryEntry>();
        foreach (var entry in entries)
        {
            if (ReadConstantKey(entry.Key) is not { Value: string text })
            {
                return null;
            }

            if (positions.TryGetValue(text, out var index))
            {
                retained[index] = new DictionaryEntry(retained[index].Key, entry.Value);
            }
            else
            {
                positions.Add(text, retained.Count);
                retained.Add(entry);
            }
        }

        return retained;
    }

    private IEnumerable<IOperation>? ReadDictionaryView(IPropertyReferenceOperation property)
    {
        var name = property.Property.Name;
        if (name is not ("Keys" or "Values") || !IsDictionaryType(property.Property.ContainingType))
        {
            return null;
        }

        return ReadDictionaryEntries(property.Instance!) is { } known
            ? ReadRetainedDictionaryEntries(known.Entries, known.DefaultComparer).Select(entry => name == "Keys" ? entry.Key : entry.Value)
            : null;
    }

    private bool? ExposesProjectedDictionaryView(IPropertyReferenceOperation property, ITypeSymbol? filterType = null)
    {
        var name = property.Property.Name;
        return name is "Keys" or "Values" && property.Instance is { } receiver
            ? ExposesProjectedDictionary(receiver, keys: name == "Keys", filterType) : null;
    }

    private bool? ExposesProjectedDictionary(IOperation receiver, bool keys, ITypeSymbol? filterType = null, IOperation? selectedKey = null)
    {
        if (ReadDictionaryProjection(receiver) is not { } projection)
        {
            return null;
        }

        var lookupKey = projection.MatchesKeys ? selectedKey : null;
        return ExposesAddedDictionaryEntries(projection, keys, filterType, selectedKey)
            || ExposesDictionaryProjection(projection.Invocation, keys, filterType, lookupKey, projection.ExcludedKeys);
    }

    private bool ExposesAddedDictionaryEntries(DictionaryProjection projection, bool keys, ITypeSymbol? filterType, IOperation? lookupKey)
    {
        if (lookupKey is not null)
        {
            return ExposesDictionaryValue(projection.AddedEntries, projection.MatchesKeys, lookupKey);
        }

        return ReadRetainedDictionaryEntries(projection.AddedEntries, projection.MatchesKeys)
            .Select(entry => keys ? entry.Key : entry.Value).Any(value => filterType is null
            ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType));
    }

    private DictionaryProjection? ReadDictionaryProjection(IOperation receiver)
    {
        var matchesKeys = true;
        var updates = new List<IInvocationOperation>();
        var source = ResolveProjectionValue(receiver);
        while (source is IInvocationOperation { Instance: { } previous } update
            && types.IsImmutableCollectionType(update.TargetMethod.ContainingType))
        {
            switch (update.TargetMethod.Name)
            {
                case "WithComparers":
                    matchesKeys &= update.TargetMethod.ContainingType.Name == "ImmutableDictionary" && UsesDefaultKeyEquality(update);
                    break;
                case Remove or RemoveRange or "Add" or AddRange or SetItem or SetItems:
                    updates.Add(update);
                    break;
                default:
                    return null;
            }

            source = ResolveProjectionValue(previous);
        }

        return source is IInvocationOperation invocation && types.IsDictionaryProjection(invocation.TargetMethod)
            ? ReadProjectedDictionaryUpdates(invocation, updates, matchesKeys && UsesDefaultKeyEquality(invocation)) : null;
    }

    private DictionaryProjection ReadProjectedDictionaryUpdates(IInvocationOperation invocation, List<IInvocationOperation> updates, bool matchesKeys)
    {
        var changes = ReadProjectedDictionaryChanges(updates, ref matchesKeys);
        var excluded = new HashSet<BoundConstant>();
        var retained = new List<(bool Adds, List<DictionaryEntry>? Entries)>();
        foreach (var (update, entries) in changes)
        {
            if (entries is null)
            {
                RetainProjectedDictionaryRemoval(update, matchesKeys, excluded, retained);
                continue;
            }

            var adds = update.TargetMethod.Name is "Add" or AddRange;
            var candidates = Enumerable.Reverse(entries).Where(entry => !matchesKeys || RetainDictionaryUpdate(entry, adds, excluded)).Reverse();
            retained.Add((adds, [.. candidates]));
        }

        var originalKeys = matchesKeys && retained.Any(update => update.Adds)
            ? ReadGuaranteedDictionaryKeys(invocation, excluded) : [];
        var added = new List<DictionaryEntry>();
        foreach (var (adds, entries) in Enumerable.Reverse(retained))
        {
            if (entries is null)
            {
                originalKeys.Clear();
                MarkPotentialDictionaryRemovals(added);
                continue;
            }

            if (adds)
            {
                RemoveShadowedDictionaryEntries(entries, originalKeys);
            }

            ApplyDictionaryUpdates(added, entries, adds, matchesKeys);
        }

        return new DictionaryProjection(invocation, matchesKeys, excluded, added);
    }

    private void RetainProjectedDictionaryRemoval(IInvocationOperation update, bool matchesKeys, HashSet<BoundConstant> excluded,
        List<(bool Adds, List<DictionaryEntry>? Entries)> retained)
    {
        if (!matchesKeys)
        {
            return;
        }

        var (keys, complete) = ReadRemovedDictionaryKeys(update);
        excluded.UnionWith(keys);
        if (!complete)
        {
            retained.Add((false, null));
        }
    }

    private HashSet<BoundConstant> ReadGuaranteedDictionaryKeys(IInvocationOperation invocation, HashSet<BoundConstant> excluded)
    {
        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        if (keySelector is null || ReadGuaranteedDictionaryInputs(GetArgument(invocation, 0)) is not { } inputs)
        {
            return [];
        }

        var keys = new HashSet<BoundConstant>();
        foreach (var input in inputs)
        {
            var projected = BindProjection(keySelector, input);
            var choices = projected.ReadProjectionValues(keySelector).Take(2).ToArray();
            if (choices.Length == 1 && ReadBoundConstant(choices[0], projected.ReadProjectionConstant) is { } key
                && !excluded.Contains(key))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    private List<ProjectionInput>? ReadGuaranteedDictionaryInputs(IOperation source)
    {
        if (!IsStableDictionarySequence(ResolveProjectionValue(source)))
        {
            return null;
        }

        var canUseSource = ReadProjectedIndexedSnapshot(source) is { } snapshot
            ? snapshot.TracksContents && snapshot.Stages.Length == 0
            : projectedInputs.Count == 0 || !source.DescendantsAndSelf().OfType<IParameterReferenceOperation>().Any(IsBoundCollection);
        return canUseSource ? ReadSequenceInputs(source, requireExact: true) : null;
    }

    private bool IsStableDictionarySequence(IOperation source)
    {
        return source is IArrayCreationOperation || GetCollectionExpression(source) is not null
            || source is IObjectCreationOperation creation && types.IsListType(creation.Constructor!.ContainingType)
                && creation.Arguments.All(argument => argument.Parameter!.Type.SpecialType == SpecialType.System_Int32);
    }

    private bool IsBoundCollection(IParameterReferenceOperation reference)
    {
        return projectedInputs.ContainsKey(reference.Parameter) && ResolveProjectionValue(reference).Type is { } type
            && types.IsCollection(type);
    }

    private bool RetainDictionaryUpdate(DictionaryEntry entry, bool adds, HashSet<BoundConstant> excluded)
    {
        if (ReadBoundConstant(entry.Key, ReadProjectionConstant) is not { } key)
        {
            return true;
        }

        return !adds && entry.ReplacesEarlierValue ? excluded.Add(key) : !excluded.Contains(key);
    }

    private List<(IInvocationOperation Update, List<DictionaryEntry>? Entries)> ReadProjectedDictionaryChanges(
        List<IInvocationOperation> updates, ref bool matchesKeys)
    {
        var changes = new List<(IInvocationOperation Update, List<DictionaryEntry>? Entries)>();
        foreach (var update in updates)
        {
            if (update.TargetMethod.Name is Remove or RemoveRange)
            {
                changes.Add((update, null));
                continue;
            }

            var entries = ReadProjectedAddedEntries(update, out var keysKnown);
            matchesKeys &= keysKnown;
            if (entries is not null)
            {
                changes.Add((update, ReadDictionaryReplacementCandidates(update, entries, matchesKeys)));
            }
        }

        return changes;
    }

    private List<DictionaryEntry>? ReadProjectedAddedEntries(IInvocationOperation update, out bool keysKnown)
    {
        keysKnown = true;
        return update.TargetMethod.Name is AddRange or SetItems ? ReadDictionaryCopySource(GetArgument(update, 0), out keysKnown)
            : [new DictionaryEntry(GetArgument(update, 0), GetArgument(update, 1))];
    }

    private bool ProjectedDictionaryValueMayCompareEqual(IOperation source, IOperation key, bool matchesKeys)
    {
        var removed = new HashSet<BoundConstant>();
        var requested = matchesKeys ? ReadBoundConstant(key, ReadProjectionConstant) : null;
        var invocation = (IInvocationOperation)ResolveProjectionValue(source);
        while (!types.IsDictionaryProjection(invocation.TargetMethod))
        {
            switch (invocation.TargetMethod.Name)
            {
                case Remove or RemoveRange when matchesKeys:
                    removed.UnionWith(ReadRemovedDictionaryKeys(invocation).Keys);
                    if (requested is { } known && removed.Contains(known))
                    {
                        return false;
                    }

                    break;
                case "Add" or AddRange or SetItem or SetItems:
                    if (ReadProjectedAddedEntries(invocation, out var keysKnown) is { } entries
                        && EarlierDictionaryValueMayCompareEqual(entries, key, matchesKeys && keysKnown, removed))
                    {
                        return true;
                    }

                    break;
            }

            invocation = (IInvocationOperation)ResolveProjectionValue(invocation.Instance!);
        }

        return MaterializedValueMayCompareEqual(invocation, key, removed);
    }

    private bool MaterializedValueMayCompareEqual(IInvocationOperation invocation, IOperation key, HashSet<BoundConstant> removed)
    {
        var source = GetArgument(invocation, 0);
        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        var matches = CreateDictionaryKeyFilter(invocation, keySelector, key, removed);
        var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == "elementSelector");
        var inputs = ReadDictionaryProjectionInputs(invocation, source, keySelector);
        var valueSelector = argument is null ? null : ReadProjectionSelector(argument.Value);
        return ExposesForProjectionInputs(source, inputs, input => matches(input) && InputMayCompareEqual(input));

        bool InputMayCompareEqual(ProjectionInput input)
        {
            if (valueSelector is not null)
            {
                var projected = BindProjection(valueSelector, input);
                return projected.ReadProjectionValues(valueSelector).Any(projected.HasOverriddenValueEquality);
            }

            var analysis = new DomainCollectionProtection(types, input.Bindings, activeIndexedAssignments);
            return input.PossibleValue is { } value && analysis.HasOverriddenValueEquality(value);
        }
    }

    private List<ProjectionInput>? ReadDictionaryViewInputs(IPropertyReferenceOperation property)
    {
        if (property.Property.Name is not ("Keys" or "Values") || property.Instance is not { } receiver)
        {
            return null;
        }

        if (ReadDictionaryView(property) is { } values)
        {
            return [.. values.Select(CreateExactProjectionInput)];
        }

        if (ReadDictionaryProjection(receiver) is not { } projection)
        {
            return null;
        }

        var invocation = projection.Invocation;
        var keys = property.Property.Name == "Keys";
        List<ProjectionInput> additions = [.. ReadRetainedDictionaryEntries(projection.AddedEntries, projection.MatchesKeys)
            .Select(entry => keys ? entry.Key : entry.Value).Select(CreateExactProjectionInput)];
        var source = GetArgument(invocation, 0);
        if (IsKnownEmpty(ResolveProjectionValue(source)))
        {
            return additions;
        }

        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        var inputs = ReadDictionaryProjectionInputs(invocation, source, keySelector) ?? [CreateProjectionInput(source)];
        if (projection.ExcludedKeys.Count > 0)
        {
            inputs = [.. inputs.Where(CreateDictionaryKeyFilter(invocation, keySelector, selectedKey: null, projection.ExcludedKeys))];
        }

        if (keys)
        {
            return ReadDictionaryViewOutputs(inputs, additions, keySelector);
        }

        var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == "elementSelector");
        if (argument is null)
        {
            inputs.AddRange(additions);
            return inputs;
        }

        return ReadDictionaryViewOutputs(inputs, additions, ReadProjectionSelector(argument.Value));
    }

    private List<ProjectionInput>? ReadDictionaryViewOutputs(List<ProjectionInput> inputs, List<ProjectionInput> additions,
        ProjectionSelector? selector)
    {
        var outputs = selector is null ? null : ReadSelectorInputs(inputs, selector, requireExact: false);
        if (outputs is null)
        {
            return additions.Count == 0 ? null : additions;
        }

        outputs.AddRange(additions);
        return outputs;
    }

    private bool ExposesDictionaryProjection(IInvocationOperation invocation, bool? keys = null, ITypeSymbol? filterType = null,
        IOperation? selectedKey = null, HashSet<BoundConstant>? excludedKeys = null)
    {
        var source = GetArgument(invocation, 0);
        var members = ((INamedTypeSymbol)invocation.Type!).TypeArguments;
        var keySelector = ReadProjectionSelector(GetArgument(invocation, 1));
        var inputs = ReadDictionaryProjectionInputs(invocation, source, keySelector);
        var canSelect = CreateDictionaryKeyFilter(invocation, keySelector, selectedKey, excludedKeys ?? NoExcludedDictionaryKeys);
        return (keys is not false && ExposesMember(keySelector, members[0]))
            || (keys is not true && ExposesValue());

        bool ExposesValue()
        {
            var argument = invocation.Arguments.FirstOrDefault(value => value.Parameter!.Name == "elementSelector");
            if (argument is not null)
            {
                return ExposesMember(ReadProjectionSelector(argument.Value), members[1]);
            }

            return ExposesForProjectionInputs(source, inputs, input => canSelect(input) && input.ExposesCollection(filterType));
        }

        bool ExposesMember(ProjectionSelector? selector, ITypeSymbol resultType)
        {
            return ExposesForProjectionInputs(source, inputs, input => canSelect(input) && (selector is null
                ? ExposesOpaqueProjection(invocation, resultType, filterType)
                : BindProjection(selector, input).ExposesProjectionValues(selector, filterType)));
        }
    }

    private List<ProjectionInput>? ReadDictionaryProjectionInputs(IInvocationOperation invocation, IOperation source,
        ProjectionSelector? keySelector)
    {
        if (invocation.TargetMethod.Name != "ToFrozenDictionary" || keySelector is null || !UsesDefaultKeyEquality(invocation)
            || ReadProjectionSourceInputs(source, requireExact: true) is not { } inputs)
        {
            return ReadProjectionSourceInputs(source);
        }

        var seen = new HashSet<(ITypeSymbol Type, object Value)>();
        foreach (var input in inputs)
        {
            var projected = BindProjection(keySelector, input);
            var keys = projected.ReadProjectionValues(keySelector).Take(2).ToArray();
            if (keys.Length != 1 || ReadBoundConstant(keys[0], projected.ReadProjectionConstant) is not { Value: { } value } key)
            {
                return inputs;
            }

            if (!seen.Add((key.Type!, value)))
            {
                return [];
            }
        }

        return inputs;
    }

    private Func<ProjectionInput, bool> CreateDictionaryKeyFilter(IInvocationOperation invocation, ProjectionSelector? selector,
        IOperation? selectedKey, HashSet<BoundConstant> excludedKeys)
    {
        var requested = selectedKey is null ? null : ReadBoundConstant(selectedKey, ReadProjectionConstant);
        if (selector is null || !UsesDefaultKeyEquality(invocation)
            || (requested is null && excludedKeys.Count == 0))
        {
            return _ => true;
        }

        return input => MatchesProjectedKey(selector, input, requested, excludedKeys);
    }

    private bool UsesDefaultKeyEquality(IInvocationOperation invocation)
    {
        return invocation.TargetMethod.Name != "ToImmutableSortedDictionary"
            && invocation.Arguments.Where(argument => argument.Parameter!.Name is "keyComparer" or "comparer")
                .All(argument => UsesDefaultComparer(argument.Value));
    }

    private bool UsesDefaultComparer(IOperation comparer)
    {
        return ReadBoundConstant(comparer, ReadProjectionConstant) is { Value: null }
            || ResolveProjectionValue(comparer) is IPropertyReferenceOperation property && types.IsDefaultComparer(property.Property);
    }

    private bool MatchesProjectedKey(ProjectionSelector selector, ProjectionInput input, BoundConstant? requested,
        HashSet<BoundConstant> excludedKeys)
    {
        var projected = BindProjection(selector, input);
        return projected.ReadProjectionValues(selector).Any(value =>
            ReadBoundConstant(value, projected.ReadProjectionConstant) is not { } candidate
            || (!excludedKeys.Contains(candidate) && (requested is not { } key
                || (SymbolEqualityComparer.Default.Equals(candidate.Type, key.Type) && Equals(candidate.Value, key.Value)))));
    }

    private static IEnumerable<DictionaryEntry> ReadRetainedDictionaryEntries(
        List<DictionaryEntry> entries, bool defaultComparer)
    {
        var seen = new HashSet<(ITypeSymbol Type, object Value)>();
        for (var index = entries.Count - 1; index >= 0; index--)
        {
            var entry = entries[index];
            if (!defaultComparer || ReadConstantKey(entry.Key) is not { } candidate)
            {
                yield return entry;
            }
            else if (!seen.Contains(candidate))
            {
                yield return entry;
                if (entry.ReplacesEarlierValue)
                {
                    seen.Add(candidate);
                }
            }
        }
    }

    private bool IsListIndexer(IPropertySymbol property)
    {
        var type = property.ContainingType;
        return property.IsIndexer && type.Arity == 1 && property.Parameters.Length == 1
            && property.OriginalDefinition.Parameters[0].Type.SpecialType == SpecialType.System_Int32
            && (types.IsImmutableCollectionType(type) || types.IsListType(type)
                || types.IsReadOnlyWrapper(type) || types.IsReadOnlyCollectionInterface(type));
    }

    private List<IOperation>? ReadListElements(IOperation source)
    {
        source = ResolveProjectionSource(source);
        if (source.Type is INamedTypeSymbol immutableType && types.IsImmutableCollectionType(immutableType))
        {
            if (immutableType.Name is not ("ImmutableArray" or "ImmutableList" or "ImmutableQueue" or "ImmutableStack"))
            {
                return null;
            }

            var values = ReadIndexedElements(source, immutableType);
            if (immutableType.Name == "ImmutableStack")
            {
                values?.Reverse();
            }

            return values;
        }

        if (GetCollectionExpression(source) is { } literal && literal.Elements.All(element => element is not ISpreadOperation))
        {
            return [.. literal.Elements];
        }

        return source switch
        {
            IConversionOperation { OperatorMethod: null } conversion => ReadListElements(conversion.Operand),
            IArrayCreationOperation { Initializer: { } initializer } => [.. ReadArrayElements(initializer)],
            IInvocationOperation invocation => ReadListInvocationElements(invocation),
            IObjectCreationOperation creation when types.HasIndexedConstructor(creation.Type!) => ReadListConstructorElements(creation),
            _ => null
        };
    }

    private static IEnumerable<IOperation> ReadArrayElements(IArrayInitializerOperation initializer)
    {
        return initializer.ElementValues.SelectMany(value => value is IArrayInitializerOperation row ? ReadArrayElements(row) : [value]);
    }

    private List<IOperation>? ReadListInvocationElements(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (types.IsEmptySequenceFactory(method))
        {
            return [];
        }

        if (types.IsEnumerableRepeat(method))
        {
            return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) switch
            {
                <= 0 => [],
                1 => [GetArgument(invocation, 0)],
                _ => null
            };
        }

        if (types.IsEnumerableProjection(method))
        {
            return ReadProjectionElements(invocation);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ReadAddedElements(invocation);
        }

        if (types.IsEnumerableElementPreserving(method))
        {
            return ReadOrderedElements(invocation);
        }

        if (types.IsEnumerableSelection(method))
        {
            return method.Name == nameof(Enumerable.OfType)
                ? ReadTypeFilteredElements(invocation)
                : ReadPartitionElements(invocation);
        }

        if (IsCollectionCopy(method))
        {
            return ReadCollectionCopy(invocation);
        }

        if (types.IsEnumerableWhere(method))
        {
            return ReadConstantPredicate(GetArgument(invocation, 1)) switch
            {
                true => ReadListElements(GetArgument(invocation, 0)),
                false => [],
                _ => null
            };
        }

        return IsReadOnlyWrapperFactory(method)
            ? ReadListElements(invocation.Instance ?? invocation.Arguments[0].Value)
            : null;
    }

    private List<IOperation>? ReadOrderedElements(IInvocationOperation invocation)
    {
        var name = invocation.TargetMethod.Name;
        if (name is nameof(Enumerable.Distinct) or "DistinctBy")
        {
            return ReadDistinctElements(invocation);
        }

        if (name is not ("AsEnumerable" or "Cast" or Reverse))
        {
            return null;
        }

        var elements = ReadListElements(GetArgument(invocation, 0));
        if (name == Reverse)
        {
            elements?.Reverse();
        }

        return elements;
    }

    private List<IOperation>? ReadDistinctElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements)
        {
            return null;
        }

        if (elements.Count <= 1)
        {
            return elements;
        }

        return HasConstantDistinctKey(invocation) ? [elements[0]] : null;
    }

    private bool HasConstantDistinctKey(IInvocationOperation invocation)
    {
        return invocation.TargetMethod.Name == "DistinctBy" && UsesDefaultDistinctComparer(invocation)
            && ReadConstantSelector(GetArgument(invocation, 1)).HasValue;
    }

    private bool UsesDefaultDistinctComparer(IInvocationOperation invocation)
    {
        if (invocation.Arguments.Length == 2)
        {
            return true;
        }

        var comparer = UnwrapPreservingConversions(GetArgument(invocation, 2));
        return comparer.ConstantValue is { HasValue: true, Value: null }
            || (comparer is IPropertyReferenceOperation property && types.IsDefaultComparer(property.Property));
    }

    private bool ExposesPreservedElements(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name != "DistinctBy")
        {
            return ExposesCopiedElements(source);
        }

        return ExposesDistinctIndexedElements(invocation, source) ?? (ReadDistinctElements(invocation) is { } elements
            ? elements.Any(ExposesUnprotectedCollection) : ExposesCopiedElements(source));
    }

    private bool? ExposesDistinctIndexedElements(IInvocationOperation invocation, IOperation source)
    {
        var reversed = false;
        while (UnwrapPreservingConversions(source) is IInvocationOperation wrapper
            && wrapper.TargetMethod.Name is "AsEnumerable" or "Cast" or Reverse
            && types.IsEnumerableElementPreserving(wrapper.TargetMethod))
        {
            reversed ^= wrapper.TargetMethod.Name == Reverse;
            source = GetArgument(wrapper, 0);
        }

        if (ReadProjectedIndexedSnapshot(source) is not { Stages.Length: > 0 } snapshot)
        {
            return null;
        }

        var indices = Enumerable.Range(0, snapshot.Elements.Count);
        if (snapshot.TracksContents && HasConstantDistinctKey(invocation))
        {
            indices = reversed ? indices.Reverse().Take(1) : indices.Take(1);
        }

        return ExposesIndexedSnapshot(snapshot.Elements, snapshot.Stages, indices);
    }

    private List<IOperation>? ReadPartitionElements(IInvocationOperation invocation)
    {
        if (IsEmptyPartition(invocation))
        {
            return [];
        }

        if (ReadRepeatedSequence(invocation) is { } repeated)
        {
            return repeated.Count switch
            {
                0 => [],
                1 => [repeated.Element],
                _ => null
            };
        }

        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements
            || ReadPartitionRange(invocation, elements.Count) is not { } range)
        {
            return null;
        }

        var (start, length) = range;
        return elements.GetRange(start, length);
    }

    private static bool IsEmptyPartition(IInvocationOperation invocation)
    {
        return GetArgument(invocation, 1).ConstantValue.Value is int count && count <= 0
            && invocation.TargetMethod.Name is nameof(Enumerable.Take) or "TakeLast";
    }

    private (IOperation Element, int Count)? ReadRepeatedSequence(IOperation source)
    {
        source = ResolveConditionalAccess(source);
        if (source is IConversionOperation { OperatorMethod: null } conversion)
        {
            return ReadRepeatedSequence(conversion.Operand);
        }

        if (source is not IInvocationOperation invocation)
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (types.IsEnumerableRepeat(method))
        {
            return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) is int count
                ? (GetArgument(invocation, 0), Math.Max(0, count))
                : null;
        }

        if (types.IsEnumerableSelection(method) && method.Name != nameof(Enumerable.OfType)
            && ReadRepeatedSequence(GetArgument(invocation, 0)) is { } repeated
            && ReadPartitionRange(invocation, repeated.Count) is { } range)
        {
            return (repeated.Element, range.Count);
        }

        return null;
    }

    private static (int Start, int Count)? ReadPartitionRange(IInvocationOperation invocation, int length)
    {
        var bound = GetArgument(invocation, 1);
        if (bound.ConstantValue.Value is int count)
        {
            return GetPartitionRange(invocation.TargetMethod.Name, length, count);
        }

        if (bound is not IRangeOperation range)
        {
            return null;
        }

        var start = ReadRangeEndpoint(range.LeftOperand, length, defaultValue: 0);
        var end = ReadRangeEndpoint(range.RightOperand, length, defaultValue: length);
        return start is int first && end is int last ? (first, Math.Max(0, last - first)) : null;
    }

    private static int? ReadRangeEndpoint(IOperation? endpoint, int length, int defaultValue)
    {
        if (endpoint is null)
        {
            return defaultValue;
        }

        return ReadIndexPosition(endpoint, length) is long position
            ? (int)Math.Max(0L, Math.Min(length, position))
            : null;
    }

    private static long? ReadIndexPosition(IOperation index, int length)
    {
        var indexType = index.SemanticModel!.Compilation.GetTypeByMetadataName("System.Index");
        if (!SymbolEqualityComparer.Default.Equals(index.Type, indexType))
        {
            return null;
        }

        return index switch
        {
            IUnaryOperation { Operand.ConstantValue.Value: int distance } => length - (long)Math.Max(0, distance),
            IConversionOperation { Operand.ConstantValue.Value: int offset } => Math.Max(0, offset),
            IObjectCreationOperation creation => ReadIndexConstructor(creation, length),
            IPropertyReferenceOperation property when SymbolEqualityComparer.Default.Equals(property.Property.ContainingType, indexType) =>
                property.Property.Name == "Start" ? 0 : length,
            _ => null
        };
    }

    private static long? ReadIndexConstructor(IObjectCreationOperation creation, int length)
    {
        if (ReadRangeBound(creation.Arguments, ordinal: 0, defaultValue: 0) is not int offset)
        {
            return null;
        }

        var fromEnd = creation.Arguments.FirstOrDefault(argument => argument.Parameter!.Ordinal == 1);
        return fromEnd is null ? offset : fromEnd.Value.ConstantValue.Value switch
        {
            true => length - (long)offset,
            false => offset,
            _ => null
        };
    }

    private static (int Start, int Count) GetPartitionRange(string methodName, int length, int count)
    {
        count = Math.Min(Math.Max(count, 0), length);
        return methodName switch
        {
            nameof(Enumerable.Skip) => (count, length - count),
            nameof(Enumerable.Take) => (0, count),
            "SkipLast" => (0, length - count),
            _ => (length - count, count)
        };
    }

    private bool ExposesSelectedElements(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == nameof(Enumerable.OfType))
        {
            return ExposesTypeFilteredSource(source, UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]));
        }

        if (ReadRepeatedSequence(invocation) is { } repeated)
        {
            return repeated.Count != 0 && ExposesUnprotectedCollection(repeated.Element);
        }

        return ReadPartitionElements(invocation) is { } elements
            ? elements.Any(ExposesUnprotectedCollection)
            : ExposesCopiedElements(source);
    }

    private bool ExposesTypeFilteredSource(IOperation source, ITypeSymbol resultType)
    {
        source = ResolveProjectionSource(source);
        if (ReadListElements(source) is { } candidates)
        {
            return candidates.Any(element => ExposesTypeFilteredElement(element, resultType));
        }

        if (source is IPropertyReferenceOperation property && ReadDictionaryView(property) is { } values)
        {
            return values.Any(element => ExposesTypeFilteredElement(element, resultType));
        }

        return source switch
        {
            IPropertyReferenceOperation view when ExposesProjectedDictionaryView(view, resultType) is bool exposes => exposes,
            IParameterReferenceOperation parameter when ReadPossibleProjectionSource(parameter) is { } possible =>
                ExposesTypeFilteredSource(possible, resultType) || types.GetCollectionElements(parameter.Type)
                    .Any(element => ExposesOpaqueProjection(parameter, element, resultType)),
            IConversionOperation { OperatorMethod: null } conversion => ExposesTypeFilteredSource(conversion.Operand, resultType),
            IConditionalOperation conditional => ExposesTypeFilteredSource(conditional.WhenTrue, resultType)
                || ExposesTypeFilteredSource(conditional.WhenFalse!, resultType),
            ICoalesceOperation coalesce => ExposesTypeFilteredSource(coalesce.Value, resultType)
                || ExposesTypeFilteredSource(coalesce.WhenNull, resultType),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => ExposesTypeFilteredSource(arm.Value, resultType)),
            ICollectionExpressionOperation literal => literal.Elements.Any(element => element is ISpreadOperation spread
                ? ExposesTypeFilteredSource(spread.Operand, resultType)
                : ExposesTypeFilteredElement(element, resultType)),
            IInvocationOperation invocation => ExposesTypeFilteredInvocation(invocation, resultType),
            _ => ExposesUnknownTypeFilteredSource(source, resultType)
        };
    }

    private bool ExposesTypeFilteredInvocation(IInvocationOperation invocation, ITypeSymbol resultType)
    {
        var method = invocation.TargetMethod;
        if (types.IsEnumerableRepeat(method))
        {
            return ExposesRepeatedElements(invocation, element => ExposesTypeFilteredElement(element, resultType));
        }

        if (types.IsEnumerableProjection(method))
        {
            return ExposesProjectedElements(invocation, resultType);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ExposesAddedElements(invocation,
                source => ExposesTypeFilteredSource(source, resultType),
                element => ExposesTypeFilteredElement(element, resultType));
        }

        if (IsCollectionCopy(method))
        {
            return ExposesTypeFilteredSource(GetCollectionCopySource(invocation), resultType);
        }

        if (types.IsEnumerableWhere(method) || types.IsEnumerableElementPreserving(method)
            || (types.IsEnumerableSelection(method) && method.Name != nameof(Enumerable.OfType)))
        {
            return ExposesTypeFilteredSource(GetArgument(invocation, 0), resultType);
        }

        return ExposesUnknownTypeFilteredSource(invocation, resultType);
    }

    private bool ExposesTypeFilteredElement(IOperation element, ITypeSymbol resultType)
    {
        element = ResolveSelectorLocal(UnwrapPreservingConversions(ResolveConditionalAccess(element)));
        return element switch
        {
            ISimpleAssignmentOperation assignment => ExposesTypeFilteredElement(assignment.Value, resultType),
            ICoalesceAssignmentOperation coalescing => ExposesCoalescingAssignment(coalescing, resultType),
            _ => ExposesTypeFilteredValue(element, resultType)
        };
    }

    private bool ExposesTypeFilteredValue(IOperation element, ITypeSymbol resultType)
    {
        if (ExposesSelectorTuple(element, resultType) is { } exposesTuple)
        {
            return exposesTuple;
        }

        if (element is IParameterReferenceOperation parameter && projectedInputs.TryGetValue(parameter.Parameter, out var input))
        {
            return input.ExposesCollection(resultType) || (!input.IsExact && HasUnprotectedType(parameter.Type)
                && ReadTypeFilterMatch(parameter, resultType) != false);
        }

        if (element is IArrayElementReferenceOperation access)
        {
            return ExposesArrayElement(access, resultType);
        }

        if (element is IPropertyReferenceOperation list && IsListIndexer(list.Property))
        {
            return ExposesPositionalElement(list, resultType);
        }

        IEnumerable<IOperation> resolved = element switch
        {
            IPropertyReferenceOperation property => ReadKnownPropertyValues(property),
            IFieldReferenceOperation field when ReadTupleElement(field) is { } value => [value],
            _ => []
        };
        var matches = resolved.Where(value => SymbolEqualityComparer.Default.Equals(element.Type, value.Type)).ToArray();
        if (matches.Length != 0)
        {
            return matches.Any(value => ExposesTypeFilteredElement(value, resultType));
        }

        if (element is IPropertyReferenceOperation member && ExposesIndexedPairMember(member, resultType) is bool exposesMember)
        {
            return exposesMember;
        }

        return ExposesUnprotectedCollection(element) && ReadTypeFilterMatch(element, resultType) != false;
    }

    private bool ExposesCoalescingAssignment(ICoalesceAssignmentOperation assignment, ITypeSymbol? filterType)
    {
        return Exposes(assignment.Target) || (CanStoreCoalescingValue(assignment) && Exposes(assignment.Value));

        bool Exposes(IOperation value) => filterType is null
            ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType);
    }

    private bool CanStoreCoalescingValue(ICoalesceAssignmentOperation assignment)
    {
        if (ReadIndexedAccess(assignment.Target) is not { } target
            || ResolveIndexedReceiver(target.Receiver) is not IParameterReferenceOperation receiver
            || FindEnclosingSelector(assignment) is not { } selector)
        {
            return true;
        }

        var writes = selector.Body.Descendants().OfType<IAssignmentOperation>()
            .Where(write => FindEnclosingSelector(write) == selector && MatchIndexedWrite(target.Indices, receiver, write) != false);
        return !HasNonNullIndexedCell(receiver.Parameter, target.Indices, selector, writes);
    }

    private bool ExposesUnknownTypeFilteredSource(IOperation source, ITypeSymbol resultType)
    {
        return !IsScalar(resultType) && ExposesCopiedElements(source);
    }

    private static bool IsScalar(ITypeSymbol type)
    {
        return type.TypeKind == TypeKind.Enum || type.SpecialType == SpecialType.System_String
            || (type.IsValueType && type.SpecialType != SpecialType.None);
    }

    private List<IOperation>? ReadTypeFilteredElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } candidates)
        {
            return null;
        }

        var resultType = UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]);
        return FilterInputs(candidates, requireExact: true, element => ReadTypeFilterMatch(element, resultType));
    }

    private static bool? ReadTypeFilterMatch(IOperation element, ITypeSymbol resultType)
    {
        element = UnwrapPreservingConversions(element);
        var model = element.SemanticModel!;
        if (element.ConstantValue is { HasValue: true, Value: null })
        {
            return false;
        }

        var compilation = (CSharpCompilation)model.Compilation;
        var conversionToResult = compilation.ClassifyConversion(UnwrapNullableType(element.Type!), resultType);
        if (!IsTypeFilterConversion(conversionToResult))
        {
            return false;
        }

        return conversionToResult.IsImplicit && model.GetTypeInfo((ExpressionSyntax)element.Syntax).Nullability.FlowState == NullableFlowState.NotNull
            ? true
            : null;
    }

    private static bool IsTypeFilterConversion(Conversion conversion)
    {
        return conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing || conversion.IsUnboxing;
    }

    private static ITypeSymbol UnwrapNullableType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;
    }

    private static bool? ReadConstantPredicate(IOperation predicate)
    {
        return ReadConstantSelector(predicate).Value as bool?;
    }

    private static Optional<object?> ReadConstantSelector(IOperation selector)
    {
        if (selector is not IDelegateCreationOperation
            {
                Target: IAnonymousFunctionOperation { Body.Operations.Length: 1 } function
            })
        {
            return default;
        }

        return function.Body.Operations.OfType<IReturnOperation>()
            .SelectMany(returned => returned.ChildOperations)
            .Select(value => value.ConstantValue)
            .FirstOrDefault();
    }

    private List<IOperation>? ReadAddedElements(IInvocationOperation invocation)
    {
        if (ReadListElements(GetArgument(invocation, 0)) is not { } elements)
        {
            return null;
        }

        var name = invocation.TargetMethod.Name;
        if (name == nameof(Enumerable.DefaultIfEmpty))
        {
            if (elements.Count != 0)
            {
                return elements;
            }

            return invocation.Arguments.Length == 2 ? [GetArgument(invocation, 1)] : null;
        }

        return AddElements(elements, name, GetArgument(invocation, 1), element => element, ReadListElements);
    }

    private bool ExposesAddedElements(
        IInvocationOperation invocation, Func<IOperation, bool> exposesSource, Func<IOperation, bool> exposesElement)
    {
        var source = GetArgument(invocation, 0);
        var methodName = invocation.TargetMethod.Name;
        if (methodName == nameof(Enumerable.DefaultIfEmpty))
        {
            return exposesSource(source) || (invocation.Arguments.Length == 2
                && !HasKnownElements(source) && exposesElement(GetArgument(invocation, 1)));
        }

        return exposesSource(source) || (methodName == nameof(Enumerable.Concat)
            ? exposesSource(GetArgument(invocation, 1))
            : exposesElement(GetArgument(invocation, 1)));
    }

    private bool HasKnownElements(IOperation source)
    {
        if (ReadListElements(source) is { } elements)
        {
            return elements.Count != 0;
        }

        if (ReadRepeatedSequence(source) is not null)
        {
            return true;
        }

        return ResolveConditionalAccess(source) is IInvocationOperation invocation
            && types.IsEnumerableElementAddition(invocation.TargetMethod)
            && invocation.TargetMethod.Name != nameof(Enumerable.Concat);
    }

    private static bool ExposesRepeatedElements(IInvocationOperation invocation, Func<IOperation, bool> exposesElement)
    {
        return ReadRangeBound(invocation.Arguments, ordinal: 1, defaultValue: 0) is not <= 0
            && exposesElement(GetArgument(invocation, 0));
    }

    private bool ExposesProjectedElements(IInvocationOperation invocation, ITypeSymbol? filterType = null)
    {
        var source = GetArgument(invocation, 0);
        var sourceInputs = ReadProjectionSourceInputs(source);
        if (sourceInputs is { Count: 0 })
        {
            return false;
        }

        var selector = ReadProjectionSelector(GetArgument(invocation, 1));
        if (invocation.TargetMethod.Name == nameof(Enumerable.SelectMany))
        {
            return ExposesFlattenedProjection(invocation, selector, source, sourceInputs, filterType);
        }

        if (selector is null)
        {
            return ExposesOpaqueProjection(invocation, filterType);
        }

        return ExposesForProjectionInputs(source, sourceInputs, input =>
            BindProjection(selector, input).ExposesProjectionValues(selector, filterType));
    }

    private bool ExposesFlattenedProjection(IInvocationOperation invocation, ProjectionSelector? collectionSelector,
        IOperation source, List<ProjectionInput>? sourceInputs, ITypeSymbol? filterType)
    {
        var returnsFlattened = invocation.TargetMethod.Parameters.Length == 2;
        var resultSelector = returnsFlattened ? null : ReadProjectionSelector(GetArgument(invocation, 2));
        if (collectionSelector is null && resultSelector is null)
        {
            return ExposesOpaqueProjection(invocation, filterType);
        }

        return ExposesForProjectionInputs(source, sourceInputs, ExposesValues);

        bool ExposesValues(ProjectionInput outer)
        {
            var projected = collectionSelector is null ? this : BindProjection(collectionSelector, outer);
            var sequences = collectionSelector is null ? [] : projected.ReadProjectionValues(collectionSelector).ToArray();
            if (returnsFlattened)
            {
                return sequences.Any(value => projected.ExposesReturnedSequence(value, filterType));
            }

            return projected.ExposesFlattenedResult(invocation, collectionSelector, resultSelector, sequences, outer, filterType);
        }
    }

    private bool ExposesFlattenedResult(IInvocationOperation invocation, ProjectionSelector? collectionSelector,
        ProjectionSelector? resultSelector, IOperation[] sequences, ProjectionInput outer,
        ITypeSymbol? filterType)
    {
        if (resultSelector is null)
        {
            return ExposesOpaqueProjection(invocation, filterType)
                && sequences.Any(sequence => !IsKnownEmpty(sequence) && ReadListElements(sequence) is not { Count: 0 });
        }

        return collectionSelector is null
            ? BindProjection(resultSelector, outer).ExposesProjectionValues(resultSelector, filterType)
            : sequences.Any(sequence => ExposesForProjectionInputs(sequence, ReadFlattenedSequenceInputs(sequence, requireExact: false), item =>
                BindProjection(resultSelector, outer, item).ExposesProjectionValues(resultSelector, filterType)));
    }

    private bool ExposesForProjectionInputs(IOperation source, List<ProjectionInput>? inputs, Func<ProjectionInput, bool> exposes)
    {
        if (IsKnownEmpty(ResolveProjectionValue(source)))
        {
            return false;
        }

        return inputs?.Any(exposes) ?? exposes(CreateProjectionInput(source));
    }

    private List<ProjectionInput>? ReadProjectionSourceInputs(IOperation source, bool requireExact = false)
    {
        var usesBoundCollection = projectedInputs.Count != 0 && source.DescendantsAndSelf().Any(operation =>
            operation is IParameterReferenceOperation or ILocalReferenceOperation
            && ResolveIndexedReceiver(operation) is IParameterReferenceOperation reference && IsBoundCollection(reference));
        return !usesBoundCollection && ReadListElements(source) is { } elements
            ? [.. elements.Select(CreateExactProjectionInput)] : ReadSequenceInputs(source, requireExact);
    }

    private List<ProjectionInput>? ReadSequenceInputs(IOperation source, bool requireExact)
    {
        if (ReadProjectedIndexedSnapshot(source) is { Stages.Length: > 0 } snapshot)
        {
            return ReadIndexedProjectionInputs(snapshot.Elements, snapshot.Stages, snapshot.TracksContents, requireExact);
        }

        source = ResolveProjectionValue(source);
        if (!requireExact && ReadRepeatedSequence(source) is { } repeated)
        {
            return repeated.Count == 0 ? [] : [CreateExactProjectionInput(repeated.Element)];
        }

        return source switch
        {
            IInvocationOperation invocation when !requireExact && types.IsEnumerableRepeat(invocation.TargetMethod) =>
                [CreateExactProjectionInput(GetArgument(invocation, 0))],
            IInvocationOperation invocation when types.IsEnumerableProjection(invocation.TargetMethod) =>
                ReadProjectionInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableWhere(invocation.TargetMethod) => ReadWhereInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableSelection(invocation.TargetMethod) => ReadSelectionInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableElementAddition(invocation.TargetMethod) =>
                ReadAddedInputs(invocation, requireExact),
            IInvocationOperation invocation when types.IsEnumerableElementPreserving(invocation.TargetMethod) =>
                ReadPreservedInputs(invocation, requireExact),
            IInvocationOperation invocation when IsCollectionCopy(invocation.TargetMethod) =>
                ReadSequenceInputs(GetCollectionCopySource(invocation), requireExact),
            IPropertyReferenceOperation property when !requireExact && ReadDictionaryViewInputs(property) is { } inputs => inputs,
            _ => ReadElementInputs(source)
        };
    }

    private List<ProjectionInput>? ReadIndexedProjectionInputs(List<IOperation> elements, ImmutableArray<IndexedMutation>[] stages,
        bool tracksContents, bool requireExact)
    {
        if (requireExact && !tracksContents)
        {
            return null;
        }

        var inputs = new List<ProjectionInput>();
        for (var index = 0; index < elements.Count; index++)
        {
            var alternatives = ReadIndexedElementAlternatives(index, elements[index], stages).ToArray();
            if (requireExact && alternatives.Length != 1)
            {
                return null;
            }

            inputs.AddRange(alternatives.Select(candidate => candidate.Analysis.CreateExactProjectionInput(candidate.Value)));
        }

        return inputs;
    }

    private List<ProjectionInput>? ReadElementInputs(IOperation source)
    {
        var elements = source.Type is { } type && types.IsMemoryView(type) ? ReadMemoryElements(source) : ReadListElements(source);
        return elements is null ? null : [.. elements.Select(CreateExactProjectionInput)];
    }

    private List<ProjectionInput>? ReadPositionalInputs(IOperation source)
    {
        return ReadSequenceInputs(source, requireExact: true);
    }

    private List<IOperation>? ReadProjectionElements(IInvocationOperation invocation)
    {
        var inputs = ReadProjectionInputs(invocation, requireExact: true);
        return inputs is null || inputs.Any(RequiresAdditionalBinding) ? null : [.. inputs.Select(input => input.Value!)];
    }

    private List<ProjectionInput>? ReadProjectionInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var inputs = ReadSequenceInputs(source, requireExact);
        if (inputs is null or { Count: 0 })
        {
            return inputs;
        }

        if (ReadProjectionSelector(GetArgument(invocation, 1)) is not { } selector)
        {
            return null;
        }

        return invocation.TargetMethod.Name == nameof(Enumerable.SelectMany)
            ? ReadFlattenedInputs(invocation, inputs, selector, requireExact) : ReadSelectorInputs(inputs, selector, requireExact);
    }

    private List<ProjectionInput>? ReadSelectorInputs(List<ProjectionInput> inputs, ProjectionSelector selector, bool requireExact)
    {
        var results = new List<ProjectionInput>();
        foreach (var input in inputs)
        {
            if (ReadSelectorInputOutputs(selector, input, requireExact) is not { } alternatives)
            {
                return null;
            }

            results.AddRange(alternatives);
        }

        return results;
    }

    private List<ProjectionInput>? ReadSelectorInputOutputs(ProjectionSelector selector, ProjectionInput input, bool requireExact)
    {
        var projected = BindProjection(selector, input);
        var outcomes = projected.ReadProjectionValues(selector).ToArray();
        var receiver = selector.Operation.Symbol.Parameters[0];
        var returned = outcomes.Where(value => ResolveIndexedReceiver(value) is IParameterReferenceOperation parameter
            && SymbolEqualityComparer.Default.Equals(parameter.Parameter, receiver)).ToArray();
        var updated = projected.CarryIndexedMutations(selector, receiver, input, returned);
        if (ReferenceEquals(input, updated))
        {
            return projected.ReadSelectorOutputs(outcomes, selector.Operation, requireExact)?.Select(projected.CreateExactProjectionInput).ToList();
        }

        if (returned.Length == outcomes.Length)
        {
            return [updated];
        }

        return requireExact ? null : [updated, .. outcomes.Except(returned).Select(value => projected.ResolveProjectionOutput(value, selector.Operation))
            .Distinct().Select(projected.CreateExactProjectionInput)];
    }

    private List<ProjectionInput>? ReadFlattenedInputs(IInvocationOperation invocation, List<ProjectionInput> inputs,
        ProjectionSelector collectionSelector, bool requireExact)
    {
        var hasResultSelector = invocation.TargetMethod.Parameters.Length == 3;
        var resultSelector = hasResultSelector ? ReadProjectionSelector(GetArgument(invocation, 2)) : null;
        if (hasResultSelector && resultSelector is null)
        {
            return null;
        }

        var results = new List<ProjectionInput>();
        foreach (var outer in inputs)
        {
            var projected = BindProjection(collectionSelector, outer);
            if (projected.ReadSelectorOutputs(projected.ReadProjectionValues(collectionSelector), collectionSelector.Operation, requireExact,
                    flatten: true) is not { } sequences)
            {
                return null;
            }

            if (!projected.AddFlattenedInputs(results, sequences, resultSelector, outer, requireExact))
            {
                return null;
            }
        }

        return results;
    }

    private bool AddFlattenedInputs(List<ProjectionInput> results, IOperation[] sequences, ProjectionSelector? resultSelector,
        ProjectionInput outer, bool requireExact)
    {
        foreach (var sequence in sequences)
        {
            if (ReadFlattenedSequenceInputs(sequence, requireExact) is not { } items)
            {
                return false;
            }

            if (resultSelector is null)
            {
                results.AddRange(items);
                continue;
            }

            foreach (var item in items)
            {
                var projected = BindProjection(resultSelector, outer, item);
                if (projected.ReadSelectorOutputs(resultSelector, requireExact) is not { } outputs)
                {
                    return false;
                }

                results.AddRange(outputs.Select(projected.CreateExactProjectionInput));
            }
        }

        return true;
    }

    private List<ProjectionInput>? ReadFlattenedSequenceInputs(IOperation sequence, bool requireExact)
    {
        if (ReadProjectedIndexedSnapshot(sequence, afterReturn: true) is { Stages.Length: > 0 } snapshot)
        {
            return ReadIndexedProjectionInputs(snapshot.Elements, snapshot.Stages, snapshot.TracksContents, requireExact);
        }

        return ReadSequenceInputs(sequence, requireExact);
    }

    private IOperation[]? ReadSelectorOutputs(ProjectionSelector selector, bool requireExact)
    {
        return ReadSelectorOutputs(ReadProjectionValues(selector), selector.Operation, requireExact);
    }

    private IOperation[]? ReadSelectorOutputs(IEnumerable<IOperation> values, IAnonymousFunctionOperation selector, bool requireExact,
        bool flatten = false)
    {
        var outputs = values.Select(value => flatten && ReadProjectedIndexedSnapshot(value, afterReturn: true) is { Stages.Length: > 0 }
            ? value : ResolveProjectionOutput(value, selector)).Distinct().ToArray();
        return outputs.Length == 0 || (requireExact && outputs.Length != 1) ? null : outputs;
    }

    private List<ProjectionInput>? ReadWhereInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var selector = ReadProjectionSelector(GetArgument(invocation, 1));
        if (ReadSequenceInputs(source, requireExact) is not { } inputs)
        {
            return Match(CreateProjectionInput(source)) == false ? [] : null;
        }

        var retained = FilterInputs(inputs, requireExact, Match);
        return selector is not null && retained is not null
            ? [.. retained.Select(input => CarryPredicateMutations(selector, input))] : retained;

        bool? Match(ProjectionInput input) => selector is null ? null
            : BindProjection(selector, input).ReadPredicate(selector);
    }

    private ProjectionInput CarryPredicateMutations(ProjectionSelector selector, ProjectionInput input)
    {
        var projected = BindProjection(selector, input);
        var retained = projected.ReadProjectionValues(selector)
            .Where(value => ReadBoundConstant(value, projected.ReadProjectionConstant) is not { Value: false });
        return projected.CarryIndexedMutations(selector, selector.Operation.Symbol.Parameters[0], input, retained);
    }

    private ProjectionInput CarryIndexedMutations(ProjectionSelector selector, IParameterSymbol receiver, ProjectionInput input,
        IEnumerable<IOperation> retainedValues, IOperation? sequenceRead = null)
    {
        if (selector.WrittenVariables.Contains(receiver, SymbolEqualityComparer.Default))
        {
            return input;
        }

        var assignments = selector.Operation.Body.Descendants().OfType<IAssignmentOperation>()
            .Where(assignment => assignment is ISimpleAssignmentOperation or ICoalesceAssignmentOperation
                && FindEnclosingSelector(assignment) == selector.Operation)
            .Select(assignment => (Assignment: assignment, Indices: ReadIndexedWriteIndices(receiver, assignment)))
            .Where(write => !write.Indices.IsEmpty).ToArray();
        if (assignments.Length == 0)
        {
            return input;
        }

        var retained = retainedValues.ToArray();
        if (retained.Length == 0)
        {
            return input;
        }

        var flow = ReadSelectorFlow(selector.Operation);
        var canReplacePrevious = flow is not null && !HasUntrackedIndexedReceiverUse(receiver, selector.Operation, sequenceRead);
        var mutations = ImmutableArray.CreateBuilder<IndexedMutation>();
        foreach (var (assignment, indices) in assignments)
        {
            var overwrites = new Lazy<ILookup<BasicBlock, int>>(() => assignments
                .Where(write => IsDefiniteIndexedStore(write.Assignment, receiver) && MatchIndices(indices, write.Indices) == true)
                .SelectMany(write => FindFlowPositions(flow!, write.Assignment))
                .ToLookup(position => position.Block, position => position.Index));
            if (retained.Any(outcome => CanReachRetainedValue(flow, assignment, outcome, overwrites, sequenceRead))
                && (assignment is not ICoalesceAssignmentOperation || !HasNonNullIndexedCell(receiver, indices, selector.Operation,
                    assignments.Where(write => MatchIndices(indices, write.Indices) != false).Select(write => write.Assignment),
                    sequenceRead)))
            {
                var analysis = new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments.Add(assignment));
                var replacesPrevious = canReplacePrevious && retained.All(outcome => !CanReachIndexedReadFromEntry(flow!, outcome, overwrites));
                ImmutableArray<IOperation> coordinates = [.. indices.Select(ResolveProjectionValue)];
                var indexedReceiver = ResolveIndexedReceiver(ReadIndexedAccess(assignment.Target)!.Value.Receiver);
                var sequenceIndex = ReadSequenceIndex(indexedReceiver, coordinates);
                mutations.Add(new IndexedMutation(coordinates, assignment.Value, analysis, replacesPrevious, sequenceIndex));
            }
        }

        return mutations.Count == 0 ? input : input.WithIndexedMutations(mutations.ToImmutable());
    }

    private long? ReadSequenceIndex(IOperation receiver, ImmutableArray<IOperation> coordinates)
    {
        if (coordinates.Length == 1)
        {
            return ReadIntegralIndex(coordinates[0].ConstantValue.Value);
        }

        if (ResolveProjectionValue(receiver) is not IArrayCreationOperation array
            || array.DimensionSizes.Length != coordinates.Length)
        {
            return null;
        }

        var position = 0L;
        for (var dimension = 0; dimension < coordinates.Length; dimension++)
        {
            if (ReadIntegralIndex(array.DimensionSizes[dimension].ConstantValue.Value) is not long size
                || ReadIntegralIndex(coordinates[dimension].ConstantValue.Value) is not long coordinate)
            {
                return null;
            }

            if (coordinate < 0 || coordinate >= size)
            {
                return -1;
            }

            position = (position * size) + coordinate;
        }

        return position;
    }

    private static bool CanReachRetainedValue(ControlFlowGraph? flow, IAssignmentOperation assignment, IOperation outcome,
        Lazy<ILookup<BasicBlock, int>> overwrites, IOperation? sequenceRead)
    {
        if (CanReachIndexedRead(flow, assignment, outcome, overwrites))
        {
            return true;
        }

        return flow is null && sequenceRead is null && assignment.Syntax.Ancestors().OfType<FinallyClauseSyntax>()
            .Any(clause => clause.Parent!.Span.Contains(outcome.Syntax.Span));
    }

    private bool IsDefiniteIndexedStore(IAssignmentOperation assignment, IParameterSymbol receiver)
    {
        var replacement = UnwrapPreservingConversions(assignment.Value);
        return assignment is ISimpleAssignmentOperation && !assignment.Value.DescendantsAndSelf().Any(value =>
            ReadIndexedAccess(value) is { } cell && IsIndexedReceiver(cell.Receiver, receiver) && CarriesIndexedPayload(value, assignment.Value)
            && (value != replacement || CheckKnownIndexedValues(value, cell, IsNonScalarValue) != false));

        static bool IsNonScalarValue(DomainCollectionProtection analysis, IOperation value)
        {
            var resolved = analysis.ResolveProjectionValue(value);
            return resolved.ConstantValue is not { HasValue: true, Value: null }
                && !IsScalar(UnwrapNullableType(resolved.Type!));
        }
    }

    private static bool CarriesIndexedPayload(IOperation read, IOperation result)
    {
        for (var operation = read; operation != result.Parent; operation = operation.Parent!)
        {
            if (operation is IAssignmentOperation || operation is IIsPatternOperation pattern
                && pattern.Pattern.Syntax.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any())
            {
                return true;
            }

            if (operation.Type is { } type && IsScalar(UnwrapNullableType(type)))
            {
                return false;
            }
        }

        return true;
    }

    private bool? ReadPredicate(ProjectionSelector selector)
    {
        var possibilities = ReadProjectionValues(selector)
            .Select(value => ReadBoundConstant(value, ReadProjectionConstant)?.Value as bool?).Distinct().Take(2).ToArray();
        return possibilities.Length == 1 ? possibilities[0] : null;
    }

    private List<ProjectionInput>? ReadSelectionInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        if (invocation.TargetMethod.Name == nameof(Enumerable.OfType))
        {
            var resultType = UnwrapNullableType(invocation.TargetMethod.TypeArguments[0]);
            return ReadSequenceInputs(source, requireExact) is { } inputs ? FilterInputs(inputs, requireExact,
                input => ReadTypeFilterMatch(new DomainCollectionProtection(types, input.Bindings, activeIndexedAssignments)
                    .ResolveProjectionValue(input.Value!), resultType)) : null;
        }

        if (IsEmptyPartition(invocation))
        {
            return [];
        }

        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is not null && ReadPartitionRange(invocation, exact.Count) is { } range)
        {
            var (start, count) = range;
            return exact.GetRange(start, count);
        }

        return requireExact ? null : exact ?? ReadSequenceInputs(source, requireExact: false);
    }

    private List<ProjectionInput>? ReadPreservedInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var name = invocation.TargetMethod.Name;
        if (name is "AsEnumerable" or "Cast" or Reverse)
        {
            var inputs = ReadSequenceInputs(source, requireExact);
            if (name == Reverse)
            {
                inputs?.Reverse();
            }

            return inputs;
        }

        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is { Count: <= 1 })
        {
            return exact;
        }

        if (exact is not null && HasConstantDistinctKey(invocation))
        {
            return [exact[0]];
        }

        return requireExact ? null : exact ?? ReadSequenceInputs(source, requireExact: false);
    }

    private List<ProjectionInput>? ReadAddedInputs(IInvocationOperation invocation, bool requireExact)
    {
        var source = GetArgument(invocation, 0);
        var name = invocation.TargetMethod.Name;
        if (name == nameof(Enumerable.DefaultIfEmpty))
        {
            return ReadDefaultInputs(invocation, source, requireExact);
        }

        if (ReadSequenceInputs(source, requireExact) is not { } inputs)
        {
            return null;
        }

        return AddElements(inputs, name, GetArgument(invocation, 1), CreateExactProjectionInput,
            sequence => ReadSequenceInputs(sequence, requireExact));
    }

    private static List<T>? AddElements<T>(List<T> inputs, string name, IOperation following, Func<IOperation, T> createElement,
        Func<IOperation, List<T>?> readSequence)
    {
        switch (name)
        {
            case nameof(Enumerable.Append):
                inputs.Add(createElement(following));
                break;
            case nameof(Enumerable.Prepend):
                inputs.Insert(0, createElement(following));
                break;
            default:
                if (readSequence(following) is not { } appended)
                {
                    return null;
                }

                inputs.AddRange(appended);
                break;
        }

        return inputs;
    }

    private List<ProjectionInput>? ReadDefaultInputs(IInvocationOperation invocation, IOperation source, bool requireExact)
    {
        var exact = ReadSequenceInputs(source, requireExact: true);
        if (exact is { Count: > 0 })
        {
            return exact;
        }

        if (!requireExact && HasKnownElements(source))
        {
            return ReadSequenceInputs(source, requireExact: false);
        }

        if (invocation.Arguments.Length != 2)
        {
            return null;
        }

        var fallback = CreateExactProjectionInput(GetArgument(invocation, 1));
        if (exact is not null)
        {
            return [fallback];
        }

        var possible = requireExact ? null : ReadSequenceInputs(source, requireExact: false);
        possible?.Add(fallback);
        return possible;
    }

    private static List<T>? FilterInputs<T>(List<T> inputs, bool requireExact, Func<T, bool?> matches)
    {
        var retained = new List<T>();
        foreach (var input in inputs)
        {
            var match = matches(input);
            if (match is null && requireExact)
            {
                return null;
            }

            if (match != false)
            {
                retained.Add(input);
            }
        }

        return retained;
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
        && ReadSelectorTupleWrites(parameter.Parameter, selector) is not { Count: 0 };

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

    private List<IOperation>? ReadListConstructorElements(IObjectCreationOperation creation)
    {
        var source = creation.Arguments.FirstOrDefault(argument => types.IsCollection(argument.Parameter!.Type));
        var elements = source is null ? [] : ReadListElements(source.Value);
        if (elements is null || creation.Initializer is null)
        {
            return elements;
        }

        foreach (var initializer in creation.Initializer.Initializers)
        {
            if (initializer is not IInvocationOperation { TargetMethod.Name: "Add", Arguments.Length: 1 } addition
                || !types.IsListType(addition.TargetMethod.ContainingType))
            {
                return null;
            }

            elements.Add(addition.Arguments[0].Value);
        }

        return elements;
    }

    private bool ExposesPositionalElement(IPropertyReferenceOperation access, ITypeSymbol? filterType = null)
    {
        var index = access.Arguments[0].Value;
        var instance = ResolveIndexedReceiver(access.Instance!);
        if (types.IsListType(access.Property.ContainingType)
            && ExposesChangedIndexedElement(access, instance, [index], (analysis, value) => analysis.ExposesIndexedValue(value, filterType)) is bool written)
        {
            return written;
        }

        var receiver = ResolveProjectionSource(instance);
        return ReadPositionalInputs(receiver) is { } elements
            ? SelectIndexedElements(elements, index).Any(element => element.ExposesCollection(filterType))
            : (HasUnprotectedType(access.Type) && (filterType is null || ReadTypeFilterMatch(access, filterType) != false))
                || ExposesFlattenedValues(receiver, filterType);
    }

    private bool ExposesArrayElement(IArrayElementReferenceOperation access, ITypeSymbol? filterType = null)
    {
        var instance = ResolveIndexedReceiver(access.ArrayReference);
        if (ExposesChangedIndexedElement(access, instance, access.Indices, (analysis, value) => analysis.ExposesIndexedValue(value, filterType)) is bool written)
        {
            return written;
        }

        var source = ResolveProjectionValue(instance);
        if (source is IArrayCreationOperation creation)
        {
            return creation.Initializer is { } initializer && ReadArrayInitializerElements(initializer, access.Indices, 0).Any(ExposesValue);
        }

        if (GetCollectionExpression(source) is { } literal)
        {
            return literal.Elements.Any(element => element is ISpreadOperation)
                ? ExposesFlattenedValues(literal, filterType)
                : SelectIndexedElements(literal.Elements, access.Indices[0]).Any(ExposesValue);
        }

        if (source is IInvocationOperation invocation && IsCollectionCopy(invocation.TargetMethod))
        {
            return ReadPositionalInputs(invocation) is { } elements
                ? SelectIndexedElements(elements, access.Indices[0]).Any(element => element.ExposesCollection(filterType))
                : ExposesAccessType() || ExposesFlattenedValues(GetCollectionCopySource(invocation), filterType);
        }

        return ExposesAccessType();

        bool ExposesValue(IOperation value) => filterType is null
            ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType);

        bool ExposesAccessType() => HasUnprotectedType(access.Type)
            && (filterType is null || ReadTypeFilterMatch(access, filterType) != false);
    }

    private bool ExposesIndexedValue(IOperation value, ITypeSymbol? filterType) => filterType is null
        ? ExposesUnprotectedCollection(value) : ExposesTypeFilteredElement(value, filterType);

    private bool? CheckKnownIndexedValues(IOperation access, (IOperation Receiver, ImmutableArray<IOperation> Indices) cell,
        Func<DomainCollectionProtection, IOperation, bool> matches)
    {
        var receiver = ResolveIndexedReceiver(cell.Receiver);
        if (ExposesChangedIndexedElement(access, receiver, cell.Indices, matches) is bool written)
        {
            return written;
        }

        return ResolveProjectionValue(receiver) switch
        {
            IArrayCreationOperation { Initializer: { } initializer } =>
                ReadArrayInitializerElements(initializer, cell.Indices, 0).Any(value => matches(this, value)),
            IObjectCreationOperation creation when types.IsListType(creation.Constructor!.ContainingType)
                && ReadListConstructorElements(creation) is { } values => SelectIndexedElements(values, cell.Indices[0]).Any(value => matches(this, value)),
            _ => null
        };
    }

    private bool? ExposesChangedIndexedElement(IOperation access, IOperation instance, ImmutableArray<IOperation> indices,
        Func<DomainCollectionProtection, IOperation, bool> matches)
    {
        var current = ExposesWrittenIndexedElement(access, instance, indices, matches);
        if (current is not null)
        {
            return current;
        }

        foreach (var mutations in ReadIndexedReceiverInputs(instance).SelectMany(input => input.IndexedMutations.Reverse()))
        {
            if (mutations.Any(write => MatchIndices(indices, write.Indices) != false && matches(write.Analysis, write.Value)))
            {
                return true;
            }

            if (mutations.Any(write => write.ReplacesPreviousValue && MatchIndices(indices, write.Indices) == true))
            {
                return false;
            }
        }

        return null;
    }

    private IEnumerable<ProjectionInput> ReadIndexedReceiverInputs(IOperation instance)
    {
        for (var receiver = instance; receiver is IParameterReferenceOperation parameter
            && projectedInputs.TryGetValue(parameter.Parameter, out var input); receiver = input.Value!)
        {
            yield return input;
        }
    }

    private bool? ExposesWrittenIndexedElement(IOperation access, IOperation instance, ImmutableArray<IOperation> indices,
        Func<DomainCollectionProtection, IOperation, bool> matches)
    {
        if (instance is not IParameterReferenceOperation receiver
            || FindEnclosingSelector(access) is not { } selector)
        {
            return null;
        }

        var assignments = selector.Body.Descendants().OfType<IAssignmentOperation>()
            .Where(assignment => FindEnclosingSelector(assignment) == selector)
            .Select(assignment => (Assignment: assignment, Match: MatchIndexedWrite(indices, receiver, assignment)))
            .Where(write => write.Match != false).ToArray();
        var flow = new Lazy<ControlFlowGraph?>(() => ReadSelectorFlow(selector));
        var trackedReceiver = new Lazy<bool>(() => !HasUntrackedIndexedReceiverUse(receiver.Parameter, selector));
        var overwrites = new Lazy<ILookup<BasicBlock, int>>(() =>
        {
            var definite = projectedInputs.GetValueOrDefault(receiver.Parameter)?.IsExact == true && trackedReceiver.Value
                ? assignments.Where(write => write.Match == true && write.Assignment is ISimpleAssignmentOperation).Select(write => write.Assignment)
                : [];
            return definite.SelectMany(assignment => FindFlowPositions(flow.Value!, assignment))
                .ToLookup(position => position.Block, position => position.Index);
        });

        var initiallyNonNull = new Lazy<bool>(() => HasNonNullIndexedCell(receiver.Parameter, indices, selector,
            assignments.Select(write => write.Assignment)));

        var reachingWrites = assignments.Where(write => !activeIndexedAssignments.Contains(write.Assignment)
                && CanReachIndexedRead(flow.Value, write.Assignment, access, overwrites)
                && (write.Match != true || write.Assignment is not ICoalesceAssignmentOperation || !initiallyNonNull.Value))
            .OrderByDescending(write => IsImmediateIndexedReplacement(write.Assignment, access));

        foreach (var (assignment, match) in reachingWrites)
        {
            var analysis = new DomainCollectionProtection(types, projectedInputs, activeIndexedAssignments.Add(assignment));
            var exposes = matches(analysis, assignment.Value);
            if (exposes || (match == true && IsImmediateIndexedReplacement(assignment, access) && trackedReceiver.Value))
            {
                return exposes;
            }
        }

        return assignments.Length != 0 && flow.Value is { } graph && !CanReachIndexedReadFromEntry(graph, access, overwrites)
            ? false : null;
    }

    private bool HasNonNullIndexedCell(IParameterSymbol receiver, ImmutableArray<IOperation> indices,
        IAnonymousFunctionOperation selector, IEnumerable<IAssignmentOperation> assignments, IOperation? sequenceRead = null)
    {
        return HasNonNullIndexedInitializer(receiver, indices, selector, sequenceRead)
            && assignments.All(assignment => assignment is ICoalesceAssignmentOperation || IsKnownNonNull(assignment.Value));
    }

    private bool HasNonNullIndexedInitializer(IParameterSymbol receiver, ImmutableArray<IOperation> indices,
        IAnonymousFunctionOperation selector, IOperation? sequenceRead)
    {
        if (projectedInputs.GetValueOrDefault(receiver)?.Value is not { } value)
        {
            return false;
        }

        var source = ResolveProjectionValue(value);
        var invocation = (IInvocationOperation)selector.Parent!.Parent!.Parent!;
        if (ReadUnfilteredInitializerSource(invocation) is not IArrayCreationOperation { Initializer: { } input }
            || !input.ElementValues.Any(element => ReferenceEquals(UnwrapPreservingConversions(element), source))
            || HasUntrackedIndexedReceiverUse(receiver, selector, sequenceRead))
        {
            return false;
        }

        IEnumerable<IOperation>? elements = source switch
        {
            IArrayCreationOperation { Initializer: { } initializer } => ReadArrayInitializerElements(initializer, indices, 0),
            IObjectCreationOperation creation when types.IsListType(creation.Constructor!.ContainingType)
                && ReadListConstructorElements(creation) is { } values => SelectIndexedElements(values, indices[0]),
            _ => null
        };
        return elements?.All(IsKnownNonNull) == true;
    }

    private bool HasUntrackedIndexedReceiverUse(IParameterSymbol receiver, IAnonymousFunctionOperation selector, IOperation? sequenceRead = null)
    {
        return selector.Body.Descendants().Where(reference => reference is IParameterReferenceOperation or ILocalReferenceOperation)
            .Any(reference => ResolveIndexedReceiver(reference, selector) is IParameterReferenceOperation resolved
                && SymbolEqualityComparer.Default.Equals(resolved.Parameter, receiver) && !IsTrackedIndexedReceiverUse(reference, selector, sequenceRead))
            || selector.Syntax.DescendantNodes().Any(node => node is RefExpressionSyntax or ArgumentSyntax { RefKindKeyword.RawKind: not 0 });
    }

    private bool IsTrackedIndexedReceiverUse(IOperation reference, IAnonymousFunctionOperation selector, IOperation? sequenceRead)
    {
        if (reference == sequenceRead)
        {
            return true;
        }

        if (FindEnclosingSelector(reference) != selector)
        {
            return false;
        }

        IOperation value = reference;
        while (value.Parent is IConversionOperation conversion && PreservesValue(conversion))
        {
            value = conversion;
        }

        var use = value.Parent!;
        if (ReadIndexedAccess(use)?.Receiver == value)
        {
            return sequenceRead is null || !IsUnsupportedIndexedWrite(use);
        }

        return use is IReturnOperation
            || IsIndexedReceiverMetadataRead(use)
            || (sequenceRead is not null && IsDictionarySequenceArgument(use))
            || (use is IVariableInitializerOperation initializer
                && IsStableIndexedAlias(((IVariableDeclaratorOperation)initializer.Parent!).Symbol, selector.Body));
    }

    private static bool IsUnsupportedIndexedWrite(IOperation cell)
    {
        while (cell.Parent is ITupleOperation tuple)
        {
            cell = tuple;
        }

        return cell.Parent switch
        {
            IIncrementOrDecrementOperation => true,
            IAssignmentOperation assignment => assignment.Target == cell
                && assignment is not (ISimpleAssignmentOperation or ICoalesceAssignmentOperation),
            _ => false
        };
    }

    private bool IsDictionarySequenceArgument(IOperation operation)
    {
        return operation is IArgumentOperation { Parent: IInvocationOperation { TargetMethod.Name: RemoveRange or AddRange or SetItems } invocation }
            && types.IsImmutableCollectionType(invocation.TargetMethod.ContainingType)
            && invocation.TargetMethod.ContainingType.Arity == 2;
    }

    private bool IsIndexedReceiverMetadataRead(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation property when property.Property.ContainingType.SpecialType == SpecialType.System_Array =>
                property.Property.Name is nameof(Array.Length) or nameof(Array.LongLength) or nameof(Array.Rank),
            IPropertyReferenceOperation property => property.Property.Name == nameof(List<>.Count)
                && types.IsListType(property.Property.ContainingType),
            IInvocationOperation { TargetMethod.ContainingType.SpecialType: SpecialType.System_Array } invocation =>
                invocation.TargetMethod.Name is nameof(Array.GetLength) or nameof(Array.GetLongLength)
                    or nameof(Array.GetLowerBound) or nameof(Array.GetUpperBound),
            _ => false
        };
    }

    private IOperation ReadUnfilteredInitializerSource(IInvocationOperation invocation)
    {
        var source = UnwrapPreservingConversions(GetArgument(invocation, 0));
        while (source is IInvocationOperation filter && types.IsEnumerableWhere(filter.TargetMethod)
            && ReadConstantPredicate(GetArgument(filter, 1)) == true)
        {
            source = UnwrapPreservingConversions(GetArgument(filter, 0));
        }

        return source;
    }

    private bool IsKnownNonNull(IOperation value)
    {
        value = ResolveProjectionValue(value);
        return value.ConstantValue.Value is not null || value is IArrayCreationOperation
            || (value is IObjectCreationOperation creation && creation.Type!.IsReferenceType);
    }

    private static bool CanReachIndexedReadFromEntry(ControlFlowGraph graph, IOperation access,
        Lazy<ILookup<BasicBlock, int>> overwrites, Func<IOperation, IEnumerable<(BasicBlock Block, int Index)>>? findPositions = null)
    {
        var reads = findPositions is null ? FindFlowPositions(graph, access) : findPositions(access);
        return reads.Take(1).All(read =>
            read.Block.IsReachable && CanReachPosition((graph.Blocks[0], -1), read, overwrites.Value));
    }

    private bool? MatchIndexedWrite(ImmutableArray<IOperation> indices, IParameterReferenceOperation receiver, IAssignmentOperation assignment)
    {
        var written = ReadIndexedWriteIndices(receiver.Parameter, assignment);
        return written.IsEmpty ? false : MatchIndices(indices, written);
    }

    private ImmutableArray<IOperation> ReadIndexedWriteIndices(IParameterSymbol receiver, IAssignmentOperation assignment)
    {
        return ReadIndexedAccess(assignment.Target) is { } target && IsIndexedReceiver(target.Receiver, receiver)
            ? target.Indices : [];
    }

    private static bool IsIndexedReceiver(IOperation instance, IParameterSymbol receiver)
    {
        return ResolveIndexedReceiver(instance) is IParameterReferenceOperation parameter
            && SymbolEqualityComparer.Default.Equals(parameter.Parameter, receiver);
    }

    private static IOperation ResolveSelectorLocal(IOperation value) =>
        value is ILocalReferenceOperation ? ResolveIndexedReceiver(value, requireUnchangedValue: true) : value;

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

    internal bool? ExposesTupleLocalComponent(ILocalReferenceOperation local, ImmutableArray<int> positions,
        ITypeSymbol source, ITypeSymbol target)
    {
        var path = ReadTupleComponentPath((INamedTypeSymbol)local.Local.Type, positions);
        if (ReadLocalTupleSnapshot(local, local, path, new TupleSnapshots()) is not { } payloads)
        {
            return null;
        }

        var compilation = (CSharpCompilation)local.SemanticModel!.Compilation;
        return !IsScalar(UnwrapNullableType(target))
            && payloads.Any(leaf => ConvertTuplePayload(leaf, compilation, source, target, 0).ExposesCollection());
    }

    private IEnumerable<TuplePayload>? ReadLocalTupleSnapshot(IOperation read, ILocalReferenceOperation local,
        ImmutableArray<string> path, TupleSnapshots snapshots)
    {
        var owner = ReadTupleOwner(local);
        if (local.Local.RefKind != RefKind.None || ReadLocalInitializer(local, owner) is not { } initializer
            || ReadTupleWrites(local.Local, owner, owner) is not { } writes)
        {
            return null;
        }

        var initial = ReadTuplePayloads(initializer.Value, [], snapshots);
        var flow = owner is IAnonymousFunctionOperation selector ? ReadTupleSelectorFlow(selector, snapshots) : ReadTupleLocalFlow(owner, snapshots);
        return flow is null ? ReadTupleSnapshotWithoutFlow(read, path, initial, writes, snapshots)
            : ReadTupleSnapshot(read, path, initial, writes, flow, snapshots);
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

    private (IOperation Receiver, ImmutableArray<IOperation> Indices)? ReadIndexedAccess(IOperation operation)
    {
        return operation switch
        {
            IArrayElementReferenceOperation array => (array.ArrayReference, array.Indices),
            IPropertyReferenceOperation { Property.IsIndexer: true } property when types.IsListType(property.Property.ContainingType) =>
                (property.Instance!, [property.Arguments[0].Value]),
            _ => null
        };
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

    private bool? MatchIndices(ImmutableArray<IOperation> left, ImmutableArray<IOperation> right)
    {
        var known = true;
        foreach (var (read, written) in left.Zip(right, (read, written) => (read, written)))
        {
            var readIndex = ReadIntegralIndex(ResolveProjectionValue(read).ConstantValue.Value);
            var writtenIndex = ReadIntegralIndex(ResolveProjectionValue(written).ConstantValue.Value);
            if (readIndex is not long readPosition || writtenIndex is not long writtenPosition)
            {
                known = false;
            }
            else if (readPosition != writtenPosition)
            {
                return false;
            }
        }

        return known ? true : null;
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

    private IEnumerable<IOperation> ReadArrayInitializerElements(
        IArrayInitializerOperation initializer, ImmutableArray<IOperation> indices, int dimension)
    {
        return SelectIndexedElements(initializer.ElementValues, indices[dimension]).SelectMany(element =>
            element is IArrayInitializerOperation nested && dimension + 1 < indices.Length
                ? ReadArrayInitializerElements(nested, indices, dimension + 1) : [element]);
    }

    private IEnumerable<T> SelectIndexedElements<T>(IReadOnlyList<T> values, IOperation index)
    {
        index = ResolveProjectionValue(index);
        if (!index.ConstantValue.HasValue)
        {
            return ReadIndexPosition(index, values.Count) is long known ? SelectPosition(values, known) : values;
        }

        return SelectPosition(values, ReadIntegralIndex(index.ConstantValue.Value) ?? -1);
    }

    private static long? ReadIntegralIndex(object? constant)
    {
        return constant switch
        {
            int value => (long)value,
            uint value => value,
            long value => value,
            ulong value when value <= long.MaxValue => (long)value,
            _ => null
        };
    }

    private static IEnumerable<T> SelectPosition<T>(IReadOnlyList<T> values, long position)
    {
        return position >= 0 && position < values.Count ? [values[(int)position]] : [];
    }

    private bool ExposesCollectionExpression(ICollectionExpressionOperation collection)
    {
        if (collection.Type is INamedTypeSymbol type && types.IsImmutableCollectionType(type))
        {
            return types.ContainsMutableCollection(type) || collection.Elements.Any(ExposesCopiedElement);
        }

        return HasUnprotectedType(collection.Type) || collection.Elements.Any(ExposesElement);
    }

    private IOperation? GetKnownTaskResult(IOperation operation)
    {
        return operation switch
        {
            IInvocationOperation invocation => GetKnownInvocationTaskResult(invocation),
            IObjectCreationOperation { Constructor: { } constructor, Arguments.Length: 1 } creation
                when types.IsValueTaskResultConstructor(constructor) => creation.Arguments[0].Value,
            IPropertyReferenceOperation property when property.Property.Name == "Result" && types.IsTaskType(property.Property.ContainingType)
                => GetKnownTaskResult(ResolveConditionalAccess(property.Instance!)),
            IAwaitOperation awaited => GetKnownTaskResult(ResolveConditionalAccess(awaited.Operation)),
            _ => null
        };
    }

    private IOperation? GetKnownInvocationTaskResult(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (invocation.Arguments.Length == 1 && types.IsTaskResultFactory(method))
        {
            return invocation.Arguments[0].Value;
        }

        if (IsTaskForwarder(method))
        {
            return GetKnownTaskResult(ResolveConditionalAccess(invocation.Instance!));
        }

        if (method.Name == "GetResult"
            && invocation.Instance is IInvocationOperation { TargetMethod.Name: "GetAwaiter", Instance: { } receiver } awaiter
            && IsTaskAwaiter(awaiter)
            && SymbolEqualityComparer.Default.Equals(method.ContainingType, awaiter.TargetMethod.ReturnType))
        {
            return GetKnownTaskResult(ResolveConditionalAccess(receiver));
        }

        return null;
    }

    private bool IsTaskAwaiter(IInvocationOperation awaiter)
    {
        return types.IsTaskType(awaiter.TargetMethod.ContainingType)
            || awaiter.Instance is IInvocationOperation { TargetMethod.Name: "ConfigureAwait" } configured
                && types.IsTaskType(configured.TargetMethod.ContainingType);
    }

    private bool ExposesInvocation(IInvocationOperation invocation) =>
        ExposesKnownInvocation(invocation) ?? ExposesOpaqueInvocation(invocation);

    private bool? ExposesKnownInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (types.IsReferenceTupleFactory(method) || types.IsKeyValuePairFactory(method))
        {
            return invocation.Arguments.Any(argument => ExposesUnprotectedCollection(argument.Value));
        }

        if (ReadBuilderSource(invocation) is { } original)
        {
            return types.ContainsMutableCollection(method.ReturnType) || ExposesUnprotectedCollection(original);
        }

        if (types.IsEnumerableElementOperator(method))
        {
            return ExposesEnumerableElement(invocation);
        }

        if (IsMemorySlice(method))
        {
            return types.ContainsMutableCollection(method.ReturnType) || ExposesSliceElements(invocation);
        }

        if (IsReadOnlyWrapperFactory(method))
        {
            return types.ContainsMutableCollection(method.ReturnType)
                || (invocation.Instance is { } receiver
                    ? ExposesCopiedElements(receiver)
                    : invocation.Arguments.Any(ExposesCollectionArgument));
        }

        if (types.IsImmutableCollectionCopy(method))
        {
            return types.ContainsMutableCollection(method.ReturnType) || invocation.Arguments.Any(ExposesCollectionArgument);
        }

        if (types.IsDictionaryProjection(method))
        {
            return ExposesDictionaryProjection(invocation);
        }

        return ExposesImmutableInvocation(invocation);
    }

    private bool? ExposesImmutableInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (!types.IsImmutableCollectionType(method.ContainingType))
        {
            return null;
        }

        if (method.Name == "Clear")
        {
            return types.ContainsMutableCollection(method.ReturnType);
        }

        if (method.Name is "Peek" or "PeekRef")
        {
            return ExposesImmutablePeek(invocation);
        }

        if (ImmutableMethodsRetainingElements.Contains(method.Name))
        {
            return types.ContainsMutableCollection(method.ReturnType)
                || (method.Name is not ("Sort" or Reverse) && invocation.Arguments.Any(ExposesCollectionArgument))
                || ExposesUnprotectedCollection(invocation.Instance!);
        }

        if (method.Name is SetItem or SetItems or Replace or GetRange or Slice)
        {
            return ExposesImmutableUpdate(invocation);
        }

        return ImmutableRemovingMethods.Contains(method.Name)
            ? types.ContainsMutableCollection(method.ReturnType)
                || (!RemovesOnlyAddedItem(invocation) && ExposesUnprotectedCollection(invocation.Instance!))
            : null;
    }

    private bool ExposesOpaqueInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (HasUnprotectedType(method.ReturnType))
        {
            return !types.IsImmutableElementFactory(method) || types.ContainsMutableCollection(method.ReturnType)
                || invocation.Arguments.Any(ExposesCollectionArgument);
        }

        return ExposesErasedPayload(method.ReturnType, invocation.Arguments)
            || (IsTaskForwarder(method) && ExposesUnprotectedCollection(invocation.Instance!));
    }

    private IOperation? ReadBuilderSource(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name is not ("ToImmutable" or "MoveToImmutable" or "DrainToImmutable")
            || method.ContainingType is not { Name: "Builder", ContainingType: { } collection }
            || !types.IsImmutableCollectionType(collection)
            || !SymbolEqualityComparer.Default.Equals(method.ReturnType, collection)
            || invocation.Instance is not { } receiver)
        {
            return null;
        }

        return ResolveConditionalAccess(receiver) is IInvocationOperation
        {
            TargetMethod.Name: "ToBuilder",
            Instance: { } original,
            Arguments.IsEmpty: true
        } toBuilder
            && SymbolEqualityComparer.Default.Equals(toBuilder.TargetMethod.ContainingType, collection)
            && SymbolEqualityComparer.Default.Equals(toBuilder.Type, method.ContainingType)
                ? original
                : null;
    }

    private bool ExposesEnumerableElement(IInvocationOperation invocation)
    {
        var source = GetArgument(invocation, 0);
        var fallback = ReadEnumerableElementFallback(invocation);
        return ReadPositionalInputs(source) is { } elements
            ? SelectEnumerableElementInputs(invocation, elements, fallback).Any(element => element.ExposesCollection())
            : HasUnprotectedType(invocation.Type) || ExposesCopiedElements(source) || ExposesOptionalCollection(fallback);
    }

    private static IOperation? ReadEnumerableElementFallback(IInvocationOperation invocation) => invocation.Arguments.FirstOrDefault(argument =>
        argument.Parameter is { Ordinal: > 0, OriginalDefinition.Type: ITypeParameterSymbol })?.Value;

    private IEnumerable<ProjectionInput> SelectEnumerableElementInputs(IInvocationOperation invocation, List<ProjectionInput> elements,
        IOperation? fallback)
    {
        var name = invocation.TargetMethod.Name;
        if (name is "ElementAt" or "ElementAtOrDefault")
        {
            return SelectIndexedElements(elements, GetArgument(invocation, 1));
        }

        if (invocation.Arguments.Length > (fallback is null ? 1 : 2))
        {
            return fallback is null ? elements : elements.Append(CreateExactProjectionInput(fallback));
        }

        if (elements.Count == 0)
        {
            return fallback is null ? [] : [CreateExactProjectionInput(fallback)];
        }

        if (name is "Single" or "SingleOrDefault" && elements.Count != 1)
        {
            return [];
        }

        var position = name is "Last" or "LastOrDefault" ? elements.Count - 1 : 0;
        return [elements[position]];
    }

    private bool ExposesOptionalCollection(IOperation? operation)
    {
        return operation is not null && ExposesUnprotectedCollection(operation);
    }

    private bool ExposesImmutablePeek(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (ReadIndexedElements(invocation.Instance, method.ContainingType) is { } elements)
        {
            var position = method.ContainingType.Name == "ImmutableStack" ? elements.Count - 1 : 0;
            return elements.Count != 0 && ExposesUnprotectedCollection(elements[position]);
        }

        return HasUnprotectedType(method.ReturnType) || ExposesCopiedElements(invocation.Instance!);
    }

    private bool IsReadOnlyWrapperFactory(IMethodSymbol method)
    {
        return method.Name == "AsReadOnly" && types.IsReadOnlyWrapper(method.ReturnType)
            && (types.IsListType(method.ContainingType) || method.ContainingType.SpecialType == SpecialType.System_Array);
    }

    private bool ExposesImmutableUpdate(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name is GetRange or Slice && HasEmptyLength(invocation, lengthOrdinal: 1))
        {
            return types.ContainsMutableCollection(method.ReturnType);
        }

        if (method.ContainingType.Arity == 1 && ReadIndexedElements(invocation, method.ContainingType) is { } elements)
        {
            return types.ContainsMutableCollection(method.ReturnType) || elements.Any(ExposesUnprotectedCollection);
        }

        if (method.ContainingType.Arity == 2 && ExposesKnownDictionaryEntries(invocation) is { } exposesEntries)
        {
            return types.ContainsMutableCollection(method.ReturnType) || exposesEntries;
        }

        var values = method.Name == Replace
            ? invocation.Arguments.Where(argument => argument.Parameter!.Ordinal == 1)
            : invocation.Arguments;
        return HasUnprotectedType(method.ReturnType) || values.Any(ExposesErasedArgument)
            || ExposesUnprotectedCollection(invocation.Instance!);
    }

    private bool? ExposesKnownDictionaryEntries(IInvocationOperation invocation)
    {
        if (ReadDictionaryEntries(invocation) is not { DefaultComparer: true } known)
        {
            return null;
        }

        foreach (var entry in ReadRetainedDictionaryEntries(known.Entries, defaultComparer: true))
        {
            if (ReadConstantKey(entry.Key) is null)
            {
                return null;
            }

            if (ExposesUnprotectedCollection(entry.Value))
            {
                return true;
            }
        }

        return false;
    }

    private List<IOperation>? ReadIndexedElements(IOperation? operation, INamedTypeSymbol collectionType)
    {
        if (operation is not null)
        {
            operation = ResolveConditionalAccess(operation);
        }

        if (IsFrameworkEmpty(operation, collectionType))
        {
            return [];
        }

        var literal = GetCollectionExpression(operation);
        if (literal is not null && SymbolEqualityComparer.Default.Equals(operation!.Type, collectionType)
            && literal.Elements.All(element => element is not ISpreadOperation))
        {
            return [.. literal.Elements];
        }

        if (operation is not IInvocationOperation invocation
            || !SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ReturnType, collectionType))
        {
            return null;
        }

        var method = invocation.TargetMethod;
        if (ReadBuilderSource(invocation) is { } original)
        {
            return ReadIndexedElements(original, collectionType);
        }

        if (types.IsImmutableElementFactory(method) || types.IsImmutableCollectionCopy(method))
        {
            return ReadIndexedFactoryElements(invocation);
        }

        if (method.Name == "Clear" && SymbolEqualityComparer.Default.Equals(method.ContainingType, collectionType))
        {
            return [];
        }

        if (!IndexedImmutableUpdates.Contains(method.Name)
            || !SymbolEqualityComparer.Default.Equals(method.ContainingType, collectionType)
            || ReadIndexedElements(invocation.Instance, collectionType) is not { } elements)
        {
            return null;
        }

        return ApplyIndexedUpdate(invocation, elements);
    }

    private List<IOperation>? ReadIndexedFactoryElements(IInvocationOperation invocation)
    {
        if (invocation.Arguments.Length == 1
            && invocation.Arguments[0].Parameter!.OriginalDefinition.Type is { TypeKind: not TypeKind.TypeParameter } input
            && types.IsCollection(input))
        {
            return ReadListElements(invocation.Arguments[0].Value);
        }

        return invocation.Arguments.All(argument => argument.Parameter!.OriginalDefinition.Type is ITypeParameterSymbol)
            ? [.. invocation.Arguments.OrderBy(argument => argument.Parameter!.Ordinal).Select(argument => argument.Value)]
            : null;
    }

    private static List<IOperation>? ApplyIndexedUpdate(IInvocationOperation invocation, List<IOperation> elements)
    {
        var methodName = invocation.TargetMethod.Name;
        switch (methodName)
        {
            case "Add" or "Push" or "Enqueue":
                elements.Add(invocation.Arguments[0].Value);
                return elements;
            case "Pop" or "Dequeue" when invocation.Arguments.IsEmpty && elements.Count != 0:
                elements.RemoveAt(methodName == "Pop" ? elements.Count - 1 : 0);
                return elements;
            case SetItem when invocation.Arguments.Length == 2
                && GetArgument(invocation, 0).ConstantValue is { HasValue: true, Value: int index }
                && index >= 0 && index < elements.Count:
                elements[index] = GetArgument(invocation, 1);
                return elements;
            case Replace when invocation.Arguments.Length == 2 && elements.Count == 1
                && RefersToSameReadOnlyField(elements[0], GetArgument(invocation, 0)):
                elements[0] = GetArgument(invocation, 1);
                return elements;
            case GetRange or Slice when invocation.Arguments.Length == 2
                && GetArgument(invocation, 0).ConstantValue is { HasValue: true, Value: int start }
                && GetArgument(invocation, 1).ConstantValue is { HasValue: true, Value: int length }
                && start >= 0 && length >= 0 && start <= elements.Count - length:
                return elements.GetRange(start, length);
            default:
                return null;
        }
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

    private bool ExposesCopiedElements(IOperation source)
    {
        if (ExposesCopiedIndexedElements(source) is { } exposesIndexed)
        {
            return exposesIndexed;
        }

        source = ResolveProjectionSource(source);
        if (IsKnownEmpty(source))
        {
            return false;
        }

        if (GetCollectionExpression(source) is { } literal)
        {
            return literal.Elements.Any(ExposesCopiedElement);
        }

        if (source is IConversionOperation { IsImplicit: true } conversion && PreservesCollectionElements(conversion))
        {
            return ExposesCopiedElements(conversion.Operand);
        }

        if (source is IPropertyReferenceOperation property && ExposesPropertyElements(property) is bool exposes)
        {
            return exposes;
        }

        return source switch
        {
            IParameterReferenceOperation parameter when ReadPossibleProjectionSource(parameter) is { } possible =>
                ExposesCopiedElements(possible) || ExposesCollectionElements(parameter),
            IConditionalOperation conditional => ExposesCopiedElements(conditional.WhenTrue)
                || ExposesCopiedElements(conditional.WhenFalse!),
            ICoalesceOperation coalesce => ExposesCopiedElements(coalesce.Value) || ExposesCopiedElements(coalesce.WhenNull),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => ExposesCopiedElements(arm.Value)),
            IArrayCreationOperation { Initializer: { } initializer } =>
                ReadArrayElements(initializer).Any(ExposesUnprotectedCollection),
            IObjectCreationOperation { Type: { } type } creation when types.RetainsConstructorElements(type) =>
                ExposesCopiedConstructorElements(creation),
            IInvocationOperation invocation => ExposesCopiedInvocationElements(invocation),
            _ => ExposesCollectionElements(source)
        };
    }

    private bool? ExposesCopiedIndexedElements(IOperation source)
    {
        if (ReadProjectedIndexedSnapshot(source) is not { Stages.Length: > 0 } snapshot)
        {
            return null;
        }

        return ExposesIndexedSnapshot(snapshot.Elements, snapshot.Stages, Enumerable.Range(0, snapshot.Elements.Count));
    }

    private bool ExposesIndexedSnapshot(List<IOperation> elements, ImmutableArray<IndexedMutation>[] stages, IEnumerable<int> indices)
    {
        return indices.SelectMany(index => ReadIndexedElementAlternatives(index, elements[index], stages))
            .Any(candidate => candidate.Analysis.ExposesUnprotectedCollection(candidate.Value));
    }

    private (List<IOperation> Elements, ImmutableArray<IndexedMutation>[] Stages, bool TracksContents)? ReadProjectedIndexedSnapshot(
        IOperation source, bool afterReturn = false)
    {
        return projectedInputs.Count != 0 && ResolveIndexedReceiver(source) is IParameterReferenceOperation parameter
            && projectedInputs.ContainsKey(parameter.Parameter) ? ReadIndexedSequenceSnapshot(source, afterReturn) : null;
    }

    private bool ExposesCopiedInvocationElements(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (types.IsEmptySequenceFactory(method))
        {
            return false;
        }

        if (types.IsEnumerableRepeat(method))
        {
            return ExposesRepeatedElements(invocation, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableProjection(method))
        {
            return ExposesProjectedElements(invocation);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ExposesAddedElements(invocation, ExposesCopiedElements, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableWhere(method))
        {
            return ReadConstantPredicate(GetArgument(invocation, 1)) != false && ExposesCopiedElements(GetArgument(invocation, 0));
        }

        if (types.IsEnumerableElementPreserving(method))
        {
            return ExposesPreservedElements(invocation);
        }

        if (types.IsEnumerableSelection(method))
        {
            return ExposesSelectedElements(invocation);
        }

        if (IsCollectionCopy(method))
        {
            return ExposesCopiedElements(GetCollectionCopySource(invocation));
        }

        if (IsMemorySlice(method))
        {
            return ExposesSliceElements(invocation);
        }

        if (types.IsMemoryProjection(method))
        {
            return ExposesMemoryProjectionElements(invocation);
        }

        return (invocation.Type is INamedTypeSymbol result && types.IsImmutableCollectionType(result))
            || IsReadOnlyWrapperFactory(method) || types.IsImmutableCollectionCopy(method)
                ? ExposesInvocation(invocation)
                : ExposesCollectionElements(invocation);
    }

    private bool ExposesCopiedConstructorElements(IObjectCreationOperation creation)
    {
        if (creation.Type is { } type && types.IsMemoryView(type) && ReadMemoryElements(creation) is { } elements)
        {
            return elements.Any(ExposesUnprotectedCollection);
        }

        return ExposesInitializer(creation.Initializer) || creation.Arguments.Any(argument =>
            argument.Parameter is { Type: var parameter } && types.IsCollection(parameter) && ExposesCopiedElements(argument.Value));
    }

    private bool ExposesCopiedElement(IOperation element)
    {
        return element is ISpreadOperation spread
            ? ExposesCopiedElements(spread.Operand)
            : ExposesUnprotectedCollection(element);
    }

    private bool RemovesOnlyAddedItem(IInvocationOperation removal)
    {
        if (removal.TargetMethod.Name != Remove || removal.Arguments.Length != 1
            || removal.Instance is not IInvocationOperation
            {
                TargetMethod.Name: "Add",
                Arguments.Length: 1
            } addition
            || !types.IsImmutableCollectionType(addition.TargetMethod.ContainingType)
            || !IsFrameworkEmpty(addition.Instance, addition.TargetMethod.ContainingType))
        {
            return false;
        }

        return RefersToSameReadOnlyField(addition.Arguments[0].Value, removal.Arguments[0].Value);
    }

    private static bool IsFrameworkEmpty(IOperation? operation, INamedTypeSymbol collectionType)
    {
        var declaringType = operation switch
        {
            IFieldReferenceOperation { Field: { Name: "Empty", IsStatic: true, IsReadOnly: true } field } => field.ContainingType,
            IPropertyReferenceOperation { Property: { Name: "Empty", IsStatic: true, IsReadOnly: true } property } => property.ContainingType,
            _ => null
        };
        return SymbolEqualityComparer.Default.Equals(declaringType, collectionType);
    }

    private bool IsKnownEmpty(IOperation operation)
    {
        if (operation.Type is not INamedTypeSymbol type)
        {
            return false;
        }

        return operation is IDefaultValueOperation ? types.IsMemoryView(type)
            : operation is IFieldReferenceOperation or IPropertyReferenceOperation
                && (types.IsImmutableCollectionType(type) || types.IsMemoryView(type)) && IsFrameworkEmpty(operation, type);
    }

    private static bool RefersToSameReadOnlyField(IOperation left, IOperation right)
    {
        return GetReadOnlyField(left) is { } field && SymbolEqualityComparer.Default.Equals(field, GetReadOnlyField(right));
    }

    private static IFieldSymbol? GetReadOnlyField(IOperation operation)
    {
        while (operation is IConversionOperation { OperatorMethod: null } conversion)
        {
            operation = conversion.Operand;
        }

        return operation is IFieldReferenceOperation
        {
            Field.IsReadOnly: true,
            Instance: null or IInstanceReferenceOperation
        } reference ? reference.Field : null;
    }

    private bool IsTaskForwarder(IMethodSymbol method)
    {
        return method.Name is "ConfigureAwait" or "AsTask" && types.IsTaskType(method.ContainingType);
    }

    private bool IsMemorySlice(IMethodSymbol method)
    {
        return method.Name == Slice && types.IsMemoryView(method.ContainingType);
    }

    private bool ExposesSliceElements(IInvocationOperation invocation)
    {
        return !HasEmptyLength(invocation, lengthOrdinal: 1)
            && (ReadMemoryElements(invocation) is { } elements
                ? elements.Any(ExposesUnprotectedCollection)
                : ExposesCopiedElements(invocation.Instance!));
    }

    private bool ExposesMemoryProjectionElements(IInvocationOperation invocation)
    {
        return !HasEmptyLength(invocation, lengthOrdinal: 2)
            && (ReadMemoryElements(invocation) is { } elements
                ? elements.Any(ExposesUnprotectedCollection)
                : ExposesCopiedElements(GetArgument(invocation, 0)));
    }

    private List<IOperation>? ReadMemoryElements(IOperation operation)
    {
        operation = ResolveProjectionSource(operation);
        if (operation is IConversionOperation conversion && PreservesCollectionElements(conversion))
        {
            return ReadMemoryElements(conversion.Operand);
        }

        if (operation.Type is not { } type || !types.IsMemoryView(type))
        {
            return ReadListElements(operation);
        }

        if (IsKnownEmpty(operation))
        {
            return [];
        }

        return operation switch
        {
            IObjectCreationOperation creation => ReadMemoryConstructorElements(creation),
            IInvocationOperation invocation => ReadMemoryInvocationElements(invocation),
            IPropertyReferenceOperation property when IsMemorySpan(property) => ReadMemoryElements(property.Instance!),
            _ => ReadListElements(operation)
        };
    }

    private List<IOperation>? ReadMemoryConstructorElements(IObjectCreationOperation creation)
    {
        if (creation.Arguments.IsEmpty)
        {
            return [];
        }

        if (creation.Arguments.Length == 1 && creation.Constructor!.OriginalDefinition.Parameters[0] is
            { RefKind: not RefKind.None, Type: ITypeParameterSymbol })
        {
            return [creation.Arguments[0].Value];
        }

        var source = creation.Arguments.First(argument => argument.Parameter!.Ordinal == 0).Value;
        return ReadMemoryRange(ReadListElements(source), creation.Arguments, offsetOrdinal: 1);
    }

    private List<IOperation>? ReadMemoryInvocationElements(IInvocationOperation invocation)
    {
        if (IsMemorySlice(invocation.TargetMethod))
        {
            return ReadMemoryRange(ReadMemoryElements(invocation.Instance!), invocation.Arguments, offsetOrdinal: 0);
        }

        return types.IsMemoryProjection(invocation.TargetMethod)
            ? ReadMemoryRange(ReadListElements(GetArgument(invocation, 0)), invocation.Arguments, offsetOrdinal: 1)
            : null;
    }

    private static List<IOperation>? ReadMemoryRange(
        List<IOperation>? elements, ImmutableArray<IArgumentOperation> arguments, int offsetOrdinal)
    {
        if (elements is null || ReadRangeBound(arguments, offsetOrdinal, 0) is not int offset)
        {
            return null;
        }

        if (offset < 0 || offset > elements.Count)
        {
            return [];
        }

        var remaining = elements.Count - offset;
        if (ReadRangeBound(arguments, offsetOrdinal + 1, remaining) is not int count)
        {
            return null;
        }

        return count >= 0 && count <= remaining ? elements.GetRange(offset, count) : [];
    }

    private static int? ReadRangeBound(ImmutableArray<IArgumentOperation> arguments, int ordinal, int defaultValue)
    {
        if (FindArgumentValue(arguments, ordinal) is not { } argument)
        {
            return defaultValue;
        }

        return argument.ConstantValue is { HasValue: true, Value: int value } ? value : null;
    }

    private static bool HasEmptyLength(IInvocationOperation invocation, int lengthOrdinal)
    {
        return invocation.Arguments.Any(argument => argument.Parameter!.Ordinal == lengthOrdinal
            && argument.Value.ConstantValue is { HasValue: true, Value: var length } && Equals(length, 0));
    }

    internal bool ExposesUnprotectedProjection(ITypeSymbol source, ITypeSymbol target, IMethodSymbol? operatorMethod)
    {
        if (IsScalar(UnwrapNullableType(target)))
        {
            return false;
        }

        if (IsStandardReadOnlyConversion(target, operatorMethod))
        {
            return types.ContainsUnprotectedCollection(target);
        }

        return operatorMethod is null
            ? types.ContainsUnprotectedCollection(source)
            : types.ContainsCollection(target) || types.ContainsCollection(source);
    }

    private bool ExposesThroughConversion(IConversionOperation conversion)
    {
        return ExposesConvertedValue(conversion.Operand, conversion.Type!, conversion.OperatorMethod);
    }

    internal bool ExposesConvertedValue(IOperation operand, ITypeSymbol target, IMethodSymbol? operatorMethod)
    {
        if (IsScalar(UnwrapNullableType(target)))
        {
            return false;
        }

        if (IsStandardReadOnlyConversion(target, operatorMethod))
        {
            return types.ContainsMutableCollection(target) || ExposesCopiedElements(operand);
        }

        if (operatorMethod is not null)
        {
            return types.ContainsCollection(target)
                || (operand.Type is { } operandType && types.ContainsCollection(operandType))
                || ExposesUnprotectedCollection(operand);
        }

        return ExposesUnprotectedCollection(operand);
    }

    private bool IsStandardReadOnlyConversion(ITypeSymbol target, IMethodSymbol? operatorMethod)
    {
        return types.IsReadOnlyView(target)
            && (operatorMethod is null || types.IsMemoryView(operatorMethod.ContainingType));
    }

    private bool PreservesCollectionElements(IConversionOperation conversion)
    {
        return conversion.OperatorMethod is null || IsStandardReadOnlyConversion(conversion.Type!, conversion.OperatorMethod);
    }

    private bool ExposesErasedPayload(ITypeSymbol resultType, ImmutableArray<IArgumentOperation> arguments)
    {
        if (!DomainStateTypes.GetTypeArguments(resultType).Any(types.HasErasedType))
        {
            return false;
        }

        return arguments.Any(ExposesErasedArgument);
    }

    private bool ExposesErasedArgument(IArgumentOperation argument)
    {
        return argument.Parameter is { Type: var parameterType } && types.HasErasedType(parameterType)
            && (types.IsCollection(parameterType)
                ? ExposesCollectionElements(argument.Value)
                : ExposesUnprotectedCollection(argument.Value));
    }

    private bool ExposesCollectionElements(IOperation operation)
    {
        operation = ResolveConditionalAccess(operation);
        if (types.GetCollectionElements(operation.Type).Any(types.ContainsUnprotectedCollection))
        {
            return true;
        }

        return operation switch
        {
            IConversionOperation conversion when PreservesCollectionElements(conversion) => ExposesCollectionElements(conversion.Operand),
            IConditionalOperation conditional => ExposesCollectionElements(conditional.WhenTrue)
                || ExposesCollectionElements(conditional.WhenFalse!),
            ICoalesceOperation coalesce => ExposesCollectionElements(coalesce.Value)
                || ExposesCollectionElements(coalesce.WhenNull),
            ISwitchExpressionOperation switchExpression => switchExpression.Arms.Any(arm => ExposesCollectionElements(arm.Value)),
            ICollectionExpressionOperation collection => collection.Elements.Any(ExposesElement),
            IArrayCreationOperation { Initializer: { } initializer } =>
                initializer.ElementValues.Any(ExposesUnprotectedCollection),
            IInvocationOperation invocation => ExposesInvocationElements(invocation),
            IPropertyReferenceOperation property => ExposesPropertyElements(property) ?? false,
            IObjectCreationOperation creation => ExposesInitializer(creation.Initializer)
                || types.RetainsConstructorElements(creation.Type!) && creation.Arguments
                    .Any(argument => types.IsCollection(argument.Parameter!.Type) && ExposesCollectionElements(argument.Value)),
            _ => false
        };
    }

    private static IOperation ResolveConditionalAccess(IOperation operation)
    {
        return operation switch
        {
            IConditionalAccessOperation access => ResolveConditionalAccess(access.WhenNotNull),
            IConditionalAccessInstanceOperation instance => ResolveConditionalAccess(GetConditionalReceiver(instance)),
            _ => operation
        };
    }

    private static IOperation GetConditionalReceiver(IOperation child)
    {
        var parent = child.Parent!;
        return parent is IConditionalAccessOperation access && ReferenceEquals(access.WhenNotNull, child)
            ? access.Operation
            : GetConditionalReceiver(parent);
    }

    private bool ExposesInvocationElements(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (types.IsEnumerableRepeat(method))
        {
            return ExposesRepeatedElements(invocation, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableProjection(method))
        {
            return ExposesProjectedElements(invocation);
        }

        if (types.IsEnumerableElementAddition(method))
        {
            return ExposesAddedElements(invocation, ExposesCopiedElements, ExposesUnprotectedCollection);
        }

        if (types.IsEnumerableElementPreserving(method))
        {
            return ExposesPreservedElements(invocation);
        }

        if (types.IsEnumerableSelection(method))
        {
            return ExposesSelectedElements(invocation);
        }

        if (IsMemorySlice(method))
        {
            return ExposesSliceElements(invocation);
        }

        if (IsCollectionCopy(method))
        {
            return ExposesCopiedElements(GetCollectionCopySource(invocation));
        }

        if (types.IsMemoryProjection(method))
        {
            return ExposesMemoryProjectionElements(invocation);
        }

        return types.IsProtectedCollectionType(method.ReturnType) && ExposesInvocation(invocation);
    }

    private bool IsCollectionCopy(IMethodSymbol method)
    {
        return types.IsEnumerableCopy(method)
            || method.Name == "ToArray" && types.RetainsConstructorElements(method.ContainingType);
    }

    private static IOperation GetCollectionCopySource(IInvocationOperation invocation)
    {
        return invocation.Instance ?? GetArgument(invocation, 0);
    }

    private List<IOperation>? ReadCollectionCopy(IInvocationOperation invocation)
    {
        var source = GetCollectionCopySource(invocation);
        return source.Type is { } type && types.IsMemoryView(type)
            ? ReadMemoryElements(source)
            : ReadListElements(source);
    }

    private bool? ExposesPropertyElements(IPropertyReferenceOperation property)
    {
        if (IsMemorySpan(property))
        {
            return ExposesCopiedElements(property.Instance!);
        }

        return ReadDictionaryView(property)?.Any(ExposesUnprotectedCollection) ?? ExposesProjectedDictionaryView(property);
    }

    private bool IsMemorySpan(IPropertyReferenceOperation property)
    {
        return property.Property.Name == "Span" && types.IsMemoryView(property.Property.ContainingType);
    }

    private bool ExposesElement(IOperation element)
    {
        return element is ISpreadOperation spread
            ? ExposesCollectionElements(spread.Operand)
            : ExposesUnprotectedCollection(element);
    }

    private bool ExposesCopy(IWithOperation copy, ImmutableHashSet<ISymbol> replaced)
    {
        var type = copy.Type!;
        if (ExposesInitializer(copy.Initializer, replaced)
            || (type.IsRecord ? types.ContainsMutableCollection(type) : HasUnprotectedType(type)))
        {
            return true;
        }

        return ExposesCopiedInitializer(copy.Operand, WithAssignedMembers(replaced, copy.Initializer));
    }

    private bool ExposesCopiedInitializer(IOperation operation, ImmutableHashSet<ISymbol> replaced)
    {
        operation = ResolveProjectionSource(operation);
        return operation switch
        {
            IWithOperation copy => ExposesCopy(copy, replaced),
            IAnonymousObjectCreationOperation anonymous => ExposesAnonymousInitializer(anonymous, replaced),
            IObjectCreationOperation creation => ExposesCreation(creation, replaced),
            IConversionOperation { OperatorMethod: null } conversion => ExposesCopiedInitializer(conversion.Operand, replaced),
            IConditionalOperation conditional => ExposesCopiedInitializer(conditional.WhenTrue, replaced)
                || ExposesCopiedInitializer(conditional.WhenFalse!, replaced),
            ICoalesceOperation coalesce => ExposesCopiedInitializer(coalesce.Value, replaced)
                || ExposesCopiedInitializer(coalesce.WhenNull, replaced),
            ISwitchExpressionOperation choice => choice.Arms.Any(arm => ExposesCopiedInitializer(arm.Value, replaced)),
            _ => operation.Type is { IsRecord: true } type
                && HasUnprotectedType(type) && HasUnknownRecordMembers(type, [], replaced)
        };
    }

    private bool ExposesCreation(IObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        var type = creation.Type!;
        if (type.IsTupleType)
        {
            return ExposesTupleCreation(creation, replaced);
        }

        if (types.IsReferenceTuple(type) || types.IsKeyValuePair(type))
        {
            return creation.Arguments.Any(argument => ExposesUnprotectedCollection(argument.Value));
        }

        if (types.IsReadOnlyWrapper(type) || types.IsReadOnlyView(type))
        {
            return types.ContainsMutableCollection(type) || ExposesCopiedConstructorElements(creation);
        }

        if (ExposesInitializer(creation.Initializer, replaced))
        {
            return true;
        }

        if (!type.IsRecord)
        {
            return HasUnprotectedType(type) || ExposesErasedPayload(type, creation.Arguments);
        }

        var overwritten = WithAssignedMembers(replaced, creation.Initializer);
        var constants = ReadArgumentConstants(creation.Arguments);
        if (HasUnprotectedType(type)
            && (types.ContainsMutableCollection(type) || HasUnknownRecordMembers(type,
                creation.Arguments.SelectMany(argument => GetPositionalProperties(argument, constants)), overwritten)))
        {
            return true;
        }

        var hasErasedArguments = DomainStateTypes.GetTypeArguments(type).Any(types.HasErasedType);
        return creation.Arguments.Any(argument => ExposesRecordArgument(argument, constants, overwritten, hasErasedArguments));
    }

    private bool ExposesTupleCreation(IObjectCreationOperation creation, ImmutableHashSet<ISymbol> replaced)
    {
        if (ExposesInitializer(creation.Initializer, replaced))
        {
            return true;
        }

        var overwritten = WithAssignedMembers(replaced, creation.Initializer);
        return creation.Arguments.Any(argument => !overwritten.OfType<IFieldSymbol>().Any(field =>
                string.Equals(GetTupleFieldName(field), argument.Parameter!.Name, StringComparison.OrdinalIgnoreCase))
            && ExposesUnprotectedCollection(argument.Value));
    }

    private bool HasUnknownRecordMembers(
        ITypeSymbol type, IEnumerable<IPropertySymbol> properties, ImmutableHashSet<ISymbol> overwritten)
    {
        var known = overwritten.Concat(properties)
            .Select(member => member.OriginalDefinition).ToImmutableHashSet(SymbolEqualityComparer.Default);
        if (known.IsEmpty)
        {
            return true;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IFieldSymbol { IsStatic: false } field && HasUnprotectedType(field.Type)
                    && !known.Contains((field.AssociatedSymbol ?? field).OriginalDefinition))
                {
                    return true;
                }

                if (member is IPropertySymbol { IsStatic: false, GetMethod: { } getter } property
                    && IsReadable(getter) && HasUnprotectedType(property.Type) && !known.Contains(property.OriginalDefinition))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool ExposesRecordArgument(IArgumentOperation argument, ImmutableDictionary<ISymbol, BoundConstant?> constants,
        ImmutableHashSet<ISymbol> replaced, bool hasErasedArguments)
    {
        var properties = GetPositionalProperties(argument, constants).ToArray();
        return properties.Length == 0
            ? hasErasedArguments && ExposesErasedArgument(argument)
            : properties.Any(property => !replaced.OfType<IPropertySymbol>().Any(member => SameProperty(member, property)))
                && ExposesUnprotectedCollection(argument.Value);
    }

    private static IEnumerable<IPropertySymbol> GetPositionalProperties(IArgumentOperation argument,
        ImmutableDictionary<ISymbol, BoundConstant?> constants)
    {
        return GetPositionalProperties(argument.Parameter, argument.SemanticModel!.Compilation, constants);
    }

    private static IEnumerable<IPropertySymbol> GetPositionalProperties(IParameterSymbol? parameter, Compilation compilation,
        ImmutableDictionary<ISymbol, BoundConstant?> constants)
    {
        if (parameter is null)
        {
            return [];
        }

        var declarations = parameter.DeclaringSyntaxReferences.Select(reference => (reference.SyntaxTree, reference.Span)).ToArray();
        return parameter.ContainingType.GetMembers(parameter.Name).OfType<IPropertySymbol>()
            .Where(property => property.DeclaringSyntaxReferences.Any(reference =>
                declarations.Contains((reference.SyntaxTree, reference.Span))))
            .Concat(GetForwardedPositionalProperties(parameter, compilation, constants));
    }

    private static IEnumerable<IPropertySymbol> GetForwardedPositionalProperties(IParameterSymbol parameter, Compilation compilation,
        ImmutableDictionary<ISymbol, BoundConstant?> constants)
    {
        var record = parameter.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
            .OfType<ParameterSyntax>().SelectMany(syntax => syntax.Ancestors().Take(2))
            .OfType<RecordDeclarationSyntax>().FirstOrDefault();
        if (record?.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault() is not { } initializer)
        {
            return [];
        }

        var model = compilation.GetSemanticModel(initializer.SyntaxTree);
        if (model.GetOperation(initializer) is not IInvocationOperation invocation)
        {
            return [];
        }

        var baseConstants = ReadArgumentConstants(invocation.Arguments, ReadConstant);
        return invocation.Arguments.Where(argument => ReadValueAlternatives(argument.Value, ReadConstant).OfType<IParameterReferenceOperation>()
                .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter.OriginalDefinition, parameter.OriginalDefinition)))
            .SelectMany(argument => GetPositionalProperties(argument.Parameter, compilation, baseConstants));

        BoundConstant? ReadConstant(IParameterSymbol input) => constants.GetValueOrDefault(input.OriginalDefinition);
    }

    private static ImmutableHashSet<ISymbol> WithAssignedMembers(
        ImmutableHashSet<ISymbol> replaced, IObjectOrCollectionInitializerOperation? initializer)
    {
        return initializer is null
            ? replaced
            : replaced.Union(initializer.Initializers.OfType<ISimpleAssignmentOperation>()
                .Select(assignment => GetAssignedMember(assignment.Target)).OfType<ISymbol>());
    }

    private bool ExposesInitializer(IObjectOrCollectionInitializerOperation? initializer, ImmutableHashSet<ISymbol>? replaced = null)
    {
        return initializer?.Initializers.Any(operation => operation switch
        {
            ISimpleAssignmentOperation assignment => IsRetainedInitializerMember(assignment.Target, replaced)
                && (ExposesUnprotectedCollection(assignment.Value)
                    || assignment.Target is IPropertyReferenceOperation property
                        && property.Arguments.Any(item => ExposesUnprotectedCollection(item.Value))),
            IInvocationOperation invocation => invocation.Arguments.Any(item => ExposesUnprotectedCollection(item.Value)),
            IMemberInitializerOperation member => IsRetainedInitializerMember(member.InitializedMember, replaced)
                && ExposesInitializer(member.Initializer),
            _ => false
        }) == true;
    }

    private static bool IsRetainedInitializerMember(IOperation operation, ImmutableHashSet<ISymbol>? replaced)
    {
        return IsReadableInitializerMember(operation)
            && (replaced is null || GetAssignedMember(operation) is not { } member || !replaced.Contains(member));
    }

    private static ISymbol? GetAssignedMember(IOperation operation)
    {
        return operation switch
        {
            IPropertyReferenceOperation { Arguments.IsEmpty: true } property => property.Property,
            IFieldReferenceOperation field => field.Field,
            _ => null
        };
    }

    private static bool IsReadableInitializerMember(IOperation operation)
    {
        if (operation is IArrayElementReferenceOperation)
        {
            return true;
        }

        ISymbol? member = operation switch
        {
            IPropertyReferenceOperation property => property.Property.GetMethod,
            IFieldReferenceOperation field => field.Field,
            _ => null
        };
        return IsReadable(member);
    }

    private static bool IsReadable(ISymbol? member)
    {
        return member?.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;
    }

    private bool HasUnprotectedType(ITypeSymbol? type)
    {
        return type is not null && types.ContainsUnprotectedCollection(type);
    }
}
