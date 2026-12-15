using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Identifiers;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

/// <summary>
/// Checks domain immutability, identifier creation, contract types, and abstraction layout.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainArchitectureAnalyzer : DiagnosticAnalyzer
{
    private const string IsTestProjectOption = "build_property.IsTestProject";
    private const string IsTestingPlatformApplicationOption = "build_property.IsTestingPlatformApplication";
    private const string GeneratedDirectory = "Generated";
    private const string MigrationsDirectory = "Migrations";

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
    [
        ArchitectureRules.ImmutableValueObject, ArchitectureRules.ImmutableEnumeration,
        ArchitectureRules.ImmutableDomainEvent, ArchitectureRules.ImmutableIdentifier,
        ArchitectureRules.RepositorySignature, ArchitectureRules.EntityParameter,
        ArchitectureRules.DomainValueProperty, ArchitectureRules.IdentifierConstructor,
        ArchitectureRules.IdentifierProperty, ArchitectureRules.DefaultIdentifier,
        ArchitectureRules.ReflectiveIdentifierCreation, DomainTypeLocationRules.Abstraction
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var options = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
            if (IsTestProject(options))
            {
                return;
            }

            var types = new ArchitectureTypes(start.Compilation);
            if (!types.HasDomainContract)
            {
                return;
            }

            if (start.Compilation.AssemblyName is { } assemblyName && DomainProjectConventionAnalyzer.IsDomainAssembly(assemblyName)
                && options.TryGetValue(ProjectTypeLayout.ProjectDirectoryOption, out var projectDirectory))
            {
                var abstractions = new AbstractionLocationAnalysis(new ProjectTypeLayout(assemblyName, projectDirectory));
                start.RegisterSemanticModelAction(abstractions.Analyze);
            }

            var repositories = new RepositorySignatureAnalysis(start.Compilation, types);
            var declarations = new DeclarationAnalysis((CSharpCompilation)start.Compilation, types, repositories);
            start.RegisterSymbolAction(declarations.Analyze, SymbolKind.NamedType);
            start.RegisterCompilationEndAction(repositories.Analyze);

            var defaults = new DefaultIdentifierAnalysis(start.Compilation, types);
            start.RegisterSyntaxNodeAction(defaults.Analyze, SyntaxKind.DefaultLiteralExpression, SyntaxKind.DefaultExpression,
                SyntaxKind.ObjectCreationExpression, SyntaxKind.ImplicitObjectCreationExpression,
                SyntaxKind.ArrayCreationExpression, SyntaxKind.InvocationExpression);
        });
    }

    internal static bool IsTestProject(AnalyzerConfigOptions options) =>
        IsEnabled(options, IsTestProjectOption) || IsEnabled(options, IsTestingPlatformApplicationOption);

    private static bool IsEnabled(AnalyzerConfigOptions options, string key) =>
        options.TryGetValue(key, out var value) && string.Equals(value, bool.TrueString, StringComparison.OrdinalIgnoreCase);

    internal static bool IsAuthorSource(Location location) =>
        location.IsInSource && !location.SourceTree.FilePath.Split('/', '\\')
            .Any(segment => string.Equals(segment, GeneratedDirectory, StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, MigrationsDirectory, StringComparison.OrdinalIgnoreCase));
}
