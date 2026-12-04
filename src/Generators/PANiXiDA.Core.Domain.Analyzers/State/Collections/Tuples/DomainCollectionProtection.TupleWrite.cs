using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace PANiXiDA.Core.Domain.Analyzers.State.Collections;

internal sealed partial class DomainCollectionProtection
{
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
}
