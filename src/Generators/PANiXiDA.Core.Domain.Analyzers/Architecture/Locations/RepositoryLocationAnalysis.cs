using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class RepositoryLocationAnalysis(ArchitectureTypes types, ProjectTypeLayout layout, bool isDomain)
{
    private const string Abstractions = "Abstractions";
    private const string InterfacePrefix = "I";
    private const string RepositorySuffix = "Repository";
    private const string AssemblyMessage = "Repository '{0}' inherits IRepository<,> and must be declared in a Domain assembly.";
    private const string AbstractionsMessage = "Repository '{0}' must reside in an Abstractions namespace.";
    private const string NamespacePrefixMessage = "Namespace '{0}' for '{1}' must start with '{2}'.";

    internal void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Interface)
        {
            return;
        }

        var contracts = types.GetRepositoryContracts(type).ToArray();
        if (contracts.Length == 0)
        {
            return;
        }

        var typeNamespace = type.ContainingNamespace!.ToDisplayString();
        var segments = typeNamespace.Split('.');
        var abstractionsIndex = Array.LastIndexOf(segments, Abstractions);
        var feature = abstractionsIndex > 0 ? segments[abstractionsIndex - 1] : null;

        CheckLocation(context, type, typeNamespace, feature);

        var expectedFeatures = contracts.Select(contract => EnglishPluralizer.Pluralize(contract.TypeArguments[1].MetadataName))
            .Distinct(StringComparer.Ordinal);
        foreach (var expectedFeature in expectedFeatures)
        {
            var expectedName = InterfacePrefix + expectedFeature + RepositorySuffix;
            if (type.MetadataName != expectedName || feature != expectedFeature)
            {
                context.ReportDiagnostic(Diagnostic.Create(DomainTypeLocationRules.RepositoryName,
                    type.Locations[0], type, expectedName, expectedFeature));
            }
        }
    }

    private void CheckLocation(SymbolAnalysisContext context, INamedTypeSymbol type, string typeNamespace, string? feature)
    {
        var rule = DomainTypeLocationRules.RepositoryLocation;
        if (!isDomain)
        {
            context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(rule, type, AssemblyMessage, type));
        }

        if (feature is null)
        {
            context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(rule, type, AbstractionsMessage, type));
        }

        var relativeFile = layout.GetRelativeFile(typeNamespace, type.Name);
        if (relativeFile is null)
        {
            context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(rule, type, NamespacePrefixMessage, typeNamespace, type, layout.NamespacePrefix));
        }
        else if (!layout.HasDeclaration(type, relativeFile))
        {
            context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(rule, type, ProjectTypeLayout.FileMessage, type, relativeFile));
        }
    }
}
