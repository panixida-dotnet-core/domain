using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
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
}
