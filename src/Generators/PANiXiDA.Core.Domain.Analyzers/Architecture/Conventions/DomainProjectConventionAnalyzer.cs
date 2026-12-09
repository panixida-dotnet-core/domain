using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;

/// <summary>
/// Enforces Domain assembly conventions on authored and generated declarations.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainProjectConventionAnalyzer : DiagnosticAnalyzer
{
    private const string AssemblySuffix = ".Domain";
    private const string CoreAssemblyName = "PANiXiDA.Core.Domain";
    private const string ProjectDirectoryOption = "build_property.ProjectDir";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        ArchitectureRules.ConcreteDomainClass, ArchitectureRules.ScalarDomainEventPayload,
        ArchitectureRules.ImmutableStaticState, ArchitectureRules.DomainObjectConstructor,
        DomainTypeLocationRules.Entity, DomainTypeLocationRules.ValueObject,
        DomainTypeLocationRules.Enumeration, DomainTypeLocationRules.DomainEvent
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var assemblyName = start.Compilation.AssemblyName;
            var options = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            if (!IsDomainAssembly(assemblyName) || DomainArchitectureAnalyzer.IsTestProject(options))
            {
                return;
            }

            var types = new ArchitectureTypes(start.Compilation);
            if (!types.HasDomainContract)
            {
                return;
            }

            var conventions = new DomainProjectConventions((CSharpCompilation)start.Compilation);
            start.RegisterSymbolAction(conventions.Analyze, SymbolKind.NamedType);

            if (assemblyName != CoreAssemblyName && options.TryGetValue(ProjectDirectoryOption, out var projectDirectory))
            {
                var locations = new DomainTypeLocationAnalysis(start.Compilation, types, projectDirectory, assemblyName!);
                start.RegisterSymbolAction(locations.Analyze, SymbolKind.NamedType);
            }
        });
    }

    internal static bool IsDomainAssembly(string? name) => name?.EndsWith(AssemblySuffix, StringComparison.Ordinal) == true;
}
