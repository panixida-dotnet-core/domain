using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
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
        var key = (read, storage, string.Join(TuplePathSeparator, path), projectedInputs, writeContext);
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
        var snapshot = payloads.Where(leaf => seen.Add((string.Join(TuplePathSeparator, leaf.Path), leaf.Value, leaf.Analysis.projectedInputs,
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

    private bool IsKnownNonNullTupleValue(IOperation value)
    {
        value = ResolveProjectionValue(value);
        if (value is IConditionalOperation conditional)
        {
            return IsKnownNonNullTupleValue(conditional.WhenTrue) && IsKnownNonNullTupleValue(conditional.WhenFalse!);
        }

        return IsKnownNonNull(value) || value.Type is { IsValueType: true } type && SymbolEqualityComparer.Default.Equals(type, UnwrapNullableType(type));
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
}
