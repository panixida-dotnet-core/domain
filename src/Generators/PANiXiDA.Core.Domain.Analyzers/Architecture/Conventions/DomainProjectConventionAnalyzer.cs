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

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        ArchitectureRules.ImmutableValueObject, ArchitectureRules.ImmutableEnumeration,
        ArchitectureRules.ImmutableDomainEvent, ArchitectureRules.ImmutableIdentifier,
        ArchitectureRules.ConcreteDomainClass, ArchitectureRules.ScalarDomainEventPayload,
        ArchitectureRules.ImmutableStaticState, ArchitectureRules.DomainObjectConstructor, ArchitectureRules.FeatureVisibility,
        DomainTypeLocationRules.Entity, DomainTypeLocationRules.ValueObject,
        DomainTypeLocationRules.Enumeration, DomainTypeLocationRules.DomainEvent,
        DomainTypeLocationRules.RepositoryLocation, DomainTypeLocationRules.RepositoryName,
        DomainTypeLocationRules.AggregateRoot, DomainTypeLocationRules.Identifier, DomainTypeLocationRules.Abstraction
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
            if (DomainArchitectureAnalyzer.IsTestProject(options))
            {
                return;
            }

            var types = new ArchitectureTypes(start.Compilation);
            if (!types.HasDomainContract)
            {
                return;
            }

            var isDomain = IsDomainAssembly(assemblyName);
            if (isDomain)
            {
                var conventions = new DomainProjectConventions((CSharpCompilation)start.Compilation);
                start.RegisterSymbolAction(conventions.Analyze, SymbolKind.NamedType);
                start.RegisterSymbolAction(AbstractionKindAnalysis.Analyze, SymbolKind.NamedType);
            }

            if (assemblyName is not null && assemblyName != CoreAssemblyName
                && options.TryGetValue(ProjectTypeLayout.ProjectDirectoryOption, out var projectDirectory))
            {
                RegisterLocationRules(start, types, projectDirectory, assemblyName, isDomain);
            }
        });
    }

    internal static bool IsDomainAssembly(string? name) => name?.EndsWith(AssemblySuffix, StringComparison.Ordinal) == true;

    private static void RegisterLocationRules(CompilationStartAnalysisContext start, ArchitectureTypes types,
        string projectDirectory, string assemblyName, bool isDomain)
    {
        var layout = new ProjectTypeLayout(assemblyName, projectDirectory);
        var repositories = new RepositoryLocationAnalysis(types, layout, isDomain);
        start.RegisterSymbolAction(repositories.Analyze, SymbolKind.NamedType);

        if (isDomain)
        {
            var locations = new DomainTypeLocationAnalysis(start.Compilation, types, projectDirectory, assemblyName);
            var aggregateRoots = new AggregateRootLocationAnalysis(types, layout);
            var identifiers = new IdentifierLocationAnalysis(types, layout);
            start.RegisterSymbolAction(locations.Analyze, SymbolKind.NamedType);
            start.RegisterSymbolAction(aggregateRoots.Analyze, SymbolKind.NamedType);
            start.RegisterSymbolAction(identifiers.Collect, SymbolKind.NamedType);
            start.RegisterCompilationEndAction(identifiers.Analyze);
        }
    }
}
