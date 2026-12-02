using System.Collections.Concurrent;
using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.State.Collections;
using PANiXiDA.Core.Domain.Analyzers.State.Types;

namespace PANiXiDA.Core.Domain.Analyzers.State;

public sealed partial class DomainStateAnalyzer
{
    private sealed partial class CompilationAnalysis(DomainStateTypes types)
    {
        private static readonly ImmutableDictionary<string, string?> WrapReturnProperties =
            ImmutableDictionary<string, string?>.Empty.Add(nameof(List<>.AsReadOnly), null);

        private readonly DomainCollectionProtection protection = new(types);
        private readonly ConcurrentDictionary<(Location Location, string Id, string Member), byte> reported = new();
        private readonly ConcurrentDictionary<ISymbol, byte> effectiveSourceBaseMembers = new(SymbolEqualityComparer.Default);
        private readonly ConcurrentQueue<(ISymbol Member, Location Location, bool CanWrapReturn)> pendingBaseViolations = new();

        public void ReportBaseCollectionViolations(CompilationAnalysisContext context)
        {
            foreach (var (member, location, canWrapReturn) in pendingBaseViolations)
            {
                if (effectiveSourceBaseMembers.ContainsKey(member.OriginalDefinition))
                {
                    Report(context.ReportDiagnostic, UnprotectedCollection, location, member,
                        properties: canWrapReturn ? WrapReturnProperties : null);
                }
            }
        }

        private void Report(
            Action<Diagnostic> report,
            DiagnosticDescriptor descriptor,
            Location location,
            ISymbol member,
            string? reason = null,
            ImmutableDictionary<string, string?>? properties = null)
        {
            var name = member.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
            if (reported.TryAdd((location, descriptor.Id, name), 0))
            {
                report(Diagnostic.Create(descriptor, location, properties, name, reason));
            }
        }
    }
}
