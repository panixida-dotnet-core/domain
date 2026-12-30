using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture;
using PANiXiDA.Core.Domain.Analyzers.State.Types;
using PANiXiDA.Core.Domain.Shared.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.State;

/// <summary>
/// Checks state declarations and collection exposure in domain entities and aggregate roots.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed partial class DomainStateAnalyzer : DiagnosticAnalyzer
{
    private const string AggregateStateId = "PDOMAIN001";
    private const string AggregateStateTitle = "Aggregate state must use domain types";
    private const string AggregateStateMessage = "Aggregate member '{0}' must store only value objects, strongly typed IDs, enumerations, or entities";
    private const string EntityStateId = "PDOMAIN002";
    private const string EntityStateTitle = "Entity state must use domain values";
    private const string EntityStateMessage = "Entity member '{0}' must store only value objects, strongly typed IDs, or enumerations";
    private const string WritableStateTitle = "Domain state must be encapsulated";
    private const string WritableStateMessage = "Domain member '{0}' {1}";
    private const string MutableCollectionId = "PDOMAIN004";
    private const string MutableCollectionTitle = "Public domain collections must use read-only types";
    private const string MutableCollectionMessage = "Public domain member '{0}' declares a mutable collection type";
    private const string UnprotectedCollectionTitle = "Exposed domain collections must be protected";
    private const string UnprotectedCollectionMessage = "Domain member '{0}' must expose collections through a standard read-only view, immutable collection, or frozen collection";
    private const string NestedAggregateId = "PDOMAIN006";
    private const string NestedAggregateTitle = "Aggregate roots cannot store aggregate roots";
    private const string NestedAggregateMessage = "Aggregate member '{0}' must reference aggregate roots by ID";

    private static readonly DiagnosticDescriptor AggregateState = new(
        AggregateStateId,
        AggregateStateTitle,
        AggregateStateMessage,
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor EntityState = new(
        EntityStateId,
        EntityStateTitle,
        EntityStateMessage,
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor WritableState = new(
        DomainDiagnosticIds.WritableState,
        WritableStateTitle,
        WritableStateMessage,
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MutableCollection = new(
        MutableCollectionId,
        MutableCollectionTitle,
        MutableCollectionMessage,
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnprotectedCollection = new(
        DomainDiagnosticIds.UnprotectedCollection,
        UnprotectedCollectionTitle,
        UnprotectedCollectionMessage,
        DomainDiagnostics.Category, DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor NestedAggregate = new(
        NestedAggregateId,
        NestedAggregateTitle,
        NestedAggregateMessage,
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
            if (DomainArchitectureAnalyzer.IsTestProject(start.Options.AnalyzerConfigOptionsProvider.GlobalOptions))
            {
                return;
            }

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
