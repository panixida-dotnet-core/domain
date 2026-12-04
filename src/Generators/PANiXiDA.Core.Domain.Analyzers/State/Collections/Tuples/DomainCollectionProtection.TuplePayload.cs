using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
    private readonly struct TuplePayload(ImmutableArray<string> path, IOperation value, DomainCollectionProtection analysis,
        bool? knownExposure = null, bool? nonNull = null, ITypeSymbol? boxedTupleType = null, int boxedTupleDepth = 0)
    {
        public ImmutableArray<string> Path { get; } = path;

        public IOperation Value { get; } = value;

        public DomainCollectionProtection Analysis { get; } = analysis;

        public bool? KnownExposure { get; } = knownExposure;

        public bool? NonNull { get; } = nonNull;

        public ITypeSymbol? BoxedTupleType { get; } = boxedTupleType;

        public int BoxedTupleDepth { get; } = boxedTupleDepth;

        public bool ExposesCollection() => KnownExposure ?? (CanContainCollection() && Analysis.ExposesUnprotectedCollection(Value));

        public bool CanContainCollection() => Value.Type is not { } type || !IsScalar(UnwrapNullableType(type));

        public bool IsKnownNonNull() => NonNull ?? (KnownExposure is null && Analysis.IsKnownNonNullTupleValue(Value));

        public bool IsKnownNull() => NonNull is false || KnownExposure is null
            && Analysis.ResolveProjectionValue(Value).ConstantValue is { HasValue: true, Value: null };

        public TuplePayload WithPath(ImmutableArray<string> updatedPath)
        {
            var depth = BoxedTupleDepth + updatedPath.Length - Path.Length;
            return new TuplePayload(updatedPath, Value, Analysis, KnownExposure, NonNull, depth >= 0 ? BoxedTupleType : null, depth);
        }

        public TuplePayload WithoutNull() => new(Path, Value, Analysis, KnownExposure, nonNull: true, BoxedTupleType, BoxedTupleDepth);

        public TuplePayload WithBoxedTuple(ITypeSymbol type, int depth) => new(Path, Value, Analysis, KnownExposure, NonNull, type, depth);
    }
}
