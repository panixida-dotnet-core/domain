using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

internal sealed class DeclarationAnalysis(CSharpCompilation compilation, ArchitectureTypes types, RepositorySignatureAnalysis repositories)
{
    private readonly Lazy<MetadataAnalysis> fullMetadata = new(() => new MetadataAnalysis(compilation));
    private readonly bool isDomainProject = compilation.AssemblyName?.EndsWith(DomainProjectConventions.AssemblySuffix,
        StringComparison.Ordinal) == true;

    internal void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var location = type.Locations.FirstOrDefault(candidate => SourceDeclarations.IsAuthored(context, candidate));
        if (location is null)
        {
            return;
        }

        var values = DomainValueKinds.Classify(type, types);
        if (values.HasRules || isDomainProject)
        {
            AnalyzeConventions(context, type, location, values);
        }

        if (type is { TypeKind: TypeKind.Class, IsAbstract: false } && types.IsEntity(type))
        {
            SignatureAnalysis.AnalyzeEntityMethods(context, type, types);
        }

        if (type.TypeKind == TypeKind.Interface && types.IsRepository(type))
        {
            repositories.AnalyzeDeclaredMethods(context, type, location);
        }
    }

    internal static Location LocationFor(ISymbol member, Location fallback) => GetAuthorLocation(member) ?? fallback;

    internal static Location? GetAuthorLocation(ISymbol member) =>
        member.Locations.FirstOrDefault(DomainArchitectureAnalyzer.IsAuthorSource);

    private void AnalyzeConventions(SymbolAnalysisContext context, INamedTypeSymbol type, Location location, DomainValueKinds values)
    {
        var declaration = type.DeclaringSyntaxReferences.First(reference => reference.SyntaxTree == location.SourceTree)
            .GetSyntax(context.CancellationToken);
        if (declaration is not TypeDeclarationSyntax typeDeclaration)
        {
            return;
        }

        var metadata = fullMetadata.Value;
        var resolved = metadata.Compilation.GetSemanticModel(declaration.SyntaxTree)
            .GetDeclaredSymbol(typeDeclaration, context.CancellationToken)!;
        if (values.HasRules)
        {
            AnalyzeValues(context, resolved, location, values, metadata);
        }

        if (isDomainProject)
        {
            DomainProjectConventions.Analyze(context, resolved, location, metadata.Types, metadata.Scalars, values);
        }
    }

    private static void AnalyzeValues(SymbolAnalysisContext context, INamedTypeSymbol type, Location location,
        DomainValueKinds values, MetadataAnalysis metadata)
    {
        if (values.ValueObject || values.Enumeration)
        {
            ValueDeclarationAnalysis.CheckValueProperties(context, type, location);
        }

        if (values.Identifier)
        {
            ValueDeclarationAnalysis.CheckIdentifier(context, type, location);
        }

        var rules = GetImmutabilityRules(type, values);
        foreach (var rule in rules)
        {
            ImmutableStateAnalysis.ReportViolations(context, type, location, rule, metadata.Types, metadata.Scalars);
        }
    }

    private static IEnumerable<DiagnosticDescriptor> GetImmutabilityRules(INamedTypeSymbol type, DomainValueKinds values)
    {
        if (values.Identifier)
        {
            yield return ArchitectureRules.ImmutableIdentifier;
        }

        if (!type.IsAbstract && values.ValueObject)
        {
            yield return ArchitectureRules.ImmutableValueObject;
        }

        if (!type.IsAbstract && values.Enumeration)
        {
            yield return ArchitectureRules.ImmutableEnumeration;
        }

        if (values.DomainEvent)
        {
            yield return ArchitectureRules.ImmutableDomainEvent;
        }
    }

    private sealed class MetadataAnalysis
    {
        internal MetadataAnalysis(CSharpCompilation compilation)
        {
            Compilation = compilation.WithOptions(compilation.Options.WithMetadataImportOptions(MetadataImportOptions.All));
            Types = new ArchitectureTypes(Compilation);
            Scalars = new ImmutableScalars(Compilation);
        }

        internal CSharpCompilation Compilation { get; }

        internal ArchitectureTypes Types { get; }

        internal ImmutableScalars Scalars { get; }
    }
}
