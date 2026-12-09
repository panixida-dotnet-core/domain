using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class AggregateRootLocationAnalysis(ArchitectureTypes types, ProjectTypeLayout layout)
{
    internal void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type is not { TypeKind: TypeKind.Class, IsAbstract: false } || !types.IsAggregateRoot(type))
        {
            return;
        }

        var expectedNamespace = layout.NamespacePrefix + EnglishPluralizer.Pluralize(type.MetadataName);
        var rule = DomainTypeLocationRules.AggregateRoot;
        if (type.ContainingNamespace!.ToDisplayString() != expectedNamespace)
        {
            context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(rule, type, ProjectTypeLayout.NamespaceMessage, type, expectedNamespace));
        }

        var relativeFile = layout.GetRelativeFile(expectedNamespace, type.Name)!;
        if (!layout.HasDeclaration(type, relativeFile))
        {
            context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(rule, type, ProjectTypeLayout.FileMessage, type, relativeFile));
        }
    }
}
