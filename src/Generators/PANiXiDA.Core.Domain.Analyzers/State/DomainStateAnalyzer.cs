using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.State.Types;
using PANiXiDA.Core.Domain.Shared;

namespace PANiXiDA.Core.Domain.Analyzers.State;

/// <summary>
/// Checks state declarations and collection exposure in domain entities and aggregate roots.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class DomainStateAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor AggregateState = new(
        "PDOMAIN001",
        "Aggregate state must use domain types",
        "Aggregate member '{0}' must store only value objects, strongly typed IDs, enumerations, or entities",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor EntityState = new(
        "PDOMAIN002",
        "Entity state must use domain values",
        "Entity member '{0}' must store only value objects, strongly typed IDs, or enumerations",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor WritableState = new(
        "PDOMAIN003",
        "Domain state must be encapsulated",
        "Domain member '{0}' {1}",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MutableCollection = new(
        "PDOMAIN004",
        "Public domain collections must use read-only types",
        "Public domain member '{0}' declares a mutable collection type",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnprotectedCollection = new(
        "PDOMAIN005",
        "Exposed domain collections must be protected",
        "Domain member '{0}' must expose collections through a standard read-only view, immutable collection, or frozen collection",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NestedAggregate = new(
        "PDOMAIN006",
        "Aggregate roots cannot store aggregate roots",
        "Aggregate member '{0}' must reference aggregate roots by ID",
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [AggregateState, EntityState, WritableState, MutableCollection, UnprotectedCollection, NestedAggregate];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var types = new DomainStateTypes(start.Compilation);
            if (!types.HasEntityContract)
            {
                return;
            }

            var analysis = new CompilationAnalysis(types);
            start.RegisterSymbolAction(analysis.AnalyzeType, SymbolKind.NamedType);
            start.RegisterOperationAction(analysis.AnalyzeReturn, OperationKind.Return, OperationKind.YieldReturn);
            start.RegisterOperationAction(analysis.AnalyzeFieldInitializer, OperationKind.FieldInitializer);
            start.RegisterOperationAction(analysis.AnalyzePropertyInitializer, OperationKind.PropertyInitializer);
            start.RegisterOperationAction(analysis.AnalyzeForwardedCollectionArgument, OperationKind.Argument);
            start.RegisterOperationAction(analysis.AnalyzeAssignmentOperation,
                OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment, OperationKind.DeconstructionAssignment);
            start.RegisterCompilationEndAction(analysis.ReportBaseCollectionViolations);
        });
    }
}
