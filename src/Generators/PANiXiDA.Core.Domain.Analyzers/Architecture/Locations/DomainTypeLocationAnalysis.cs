using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class DomainTypeLocationAnalysis(Compilation compilation, ArchitectureTypes types, string projectDirectory, string assemblyName)
{
    private const string Entities = "Entities";
    private const string ValueObjects = "ValueObjects";
    private const string Enumerations = "Enumerations";
    private const string Events = "Events";
    private const string Common = "Common";
    private const string SourceExtension = ".cs";
    private const string EntityNamespaceMessage = "Entity '{0}' must have a singular name and reside in namespace '<owner>.{1}.{2}'.";
    private const string CategoryNamespaceMessage = "Type '{0}' must reside in a '.{1}' namespace.";
    private const string OwnerMessage = "Type '{0}' must have an aggregate root or entity in namespace '{1}'.";
    private const string NamespacePrefixMessage = "Namespace '{0}' for '{1}' must start with '{2}'.";
    private const string FileMessage = "Type '{0}' must be declared in '{1}'.";

    private readonly string projectPath = NormalizePath(projectDirectory);
    private readonly HashSet<string> sourcePaths = new(compilation.SyntaxTrees.Select(tree => NormalizePath(tree.FilePath)), StringComparer.Ordinal);
    private readonly string namespacePrefix = assemblyName + ".";

    internal void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Class)
        {
            return;
        }

        if (!type.IsAbstract)
        {
            CheckConcreteType(context, type);
        }

        if (types.IsEnumeration(type))
        {
            CheckCategory(context, type, Enumerations, DomainTypeLocationRules.Enumeration);
        }
    }

    private void CheckConcreteType(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        if (types.IsEntity(type) && !types.IsAggregateRoot(type))
        {
            CheckEntity(context, type);
        }

        if (types.IsValueObject(type))
        {
            CheckCategory(context, type, ValueObjects, DomainTypeLocationRules.ValueObject);
        }

        if (types.IsDomainEvent(type))
        {
            CheckCategory(context, type, Events, DomainTypeLocationRules.DomainEvent);
        }
    }

    private void CheckEntity(SymbolAnalysisContext context, INamedTypeSymbol type)
    {
        var plural = EnglishPluralizer.Pluralize(type.MetadataName);
        var entityNamespace = type.ContainingNamespace!;
        if (entityNamespace.Name != plural || entityNamespace.ContainingNamespace!.Name != Entities)
        {
            Report(context, type, DomainTypeLocationRules.Entity, EntityNamespaceMessage, type, Entities, plural);
            return;
        }

        CheckOwner(context, type, entityNamespace.ContainingNamespace!.ContainingNamespace!, DomainTypeLocationRules.Entity);
        CheckPath(context, type, DomainTypeLocationRules.Entity);
    }

    private void CheckCategory(SymbolAnalysisContext context, INamedTypeSymbol type, string category, DiagnosticDescriptor rule)
    {
        var typeNamespace = type.ContainingNamespace!;
        if (typeNamespace.Name != category || typeNamespace.ContainingNamespace!.IsGlobalNamespace)
        {
            Report(context, type, rule, CategoryNamespaceMessage, type, category);
            return;
        }

        var ownerNamespace = typeNamespace.ContainingNamespace!;
        if (category != Events && !(category == Enumerations && ownerNamespace.ToDisplayString() == namespacePrefix + Common))
        {
            CheckOwner(context, type, ownerNamespace, rule);
        }

        CheckPath(context, type, rule);
    }

    private void CheckOwner(SymbolAnalysisContext context, INamedTypeSymbol type, INamespaceSymbol ownerNamespace, DiagnosticDescriptor rule)
    {
        var mergedNamespace = compilation.GetCompilationNamespace(ownerNamespace)!;
        if (!mergedNamespace.GetTypeMembers().Any(ContainsDomainOwner))
        {
            Report(context, type, rule, OwnerMessage, type, ownerNamespace);
        }
    }

    private bool ContainsDomainOwner(INamedTypeSymbol type) =>
        (type is { TypeKind: TypeKind.Class, IsAbstract: false }
            && DomainProjectConventionAnalyzer.IsDomainAssembly(type.ContainingAssembly!.Name)
            && types.IsEntity(type))
        || type.GetTypeMembers().Any(ContainsDomainOwner);

    private void CheckPath(SymbolAnalysisContext context, INamedTypeSymbol type, DiagnosticDescriptor rule)
    {
        var actualNamespace = type.ContainingNamespace!.ToDisplayString();
        if (!actualNamespace.StartsWith(namespacePrefix, StringComparison.Ordinal))
        {
            Report(context, type, rule, NamespacePrefixMessage, actualNamespace, type.Name, namespacePrefix);
            return;
        }

        var directory = actualNamespace.Substring(namespacePrefix.Length).Replace('.', Path.DirectorySeparatorChar);
        var relativePath = Path.Combine(directory, type.Name + SourceExtension);
        var expectedPath = Path.Combine(projectPath, relativePath);
        if (!sourcePaths.Contains(expectedPath))
        {
            Report(context, type, rule, FileMessage, type, relativePath);
        }
    }

    private static string NormalizePath(string path) => path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    private static void Report(SymbolAnalysisContext context, INamedTypeSymbol type, DiagnosticDescriptor rule, string message, params object[] arguments)
    {
        var location = SourceDeclarations.GetAuthoredLocation(context, type) ?? SourceDeclarations.GetSourceLocation(type);
        context.ReportDiagnostic(Diagnostic.Create(rule, location, string.Format(CultureInfo.InvariantCulture, message, arguments)));
    }
}
