using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

/// <summary>
/// Enforces Domain assembly conventions on authored and generated declarations.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainProjectConventionAnalyzer : DiagnosticAnalyzer
{
    private const string AssemblySuffix = ".Domain";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        ArchitectureRules.ConcreteDomainClass, ArchitectureRules.ScalarDomainEventPayload,
        ArchitectureRules.ImmutableStaticState, ArchitectureRules.DomainObjectConstructor
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.AssemblyName?.EndsWith(AssemblySuffix, StringComparison.Ordinal) != true
                || DomainArchitectureAnalyzer.IsTestProject(start.Options.AnalyzerConfigOptionsProvider.GlobalOptions)
                || !new ArchitectureTypes(start.Compilation).HasDomainContract)
            {
                return;
            }

            var conventions = new DomainProjectConventions((CSharpCompilation)start.Compilation);
            start.RegisterSymbolAction(conventions.Analyze, SymbolKind.NamedType);
        });
    }
}
