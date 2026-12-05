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
        var location = GetAuthorLocation(type);
        if (location is null)
        {
            return;
        }

        var isIdentifier = type.TypeKind is TypeKind.Class or TypeKind.Struct && types.IsIdentifier(type);
        var isValueObject = types.IsValueObject(type);
        var isEnumeration = types.IsEnumeration(type);
        var isEvent = !type.IsAbstract && types.IsDomainEvent(type);
        var hasValueRules = isIdentifier || isValueObject || isEnumeration || isEvent;
        if (type.DeclaringSyntaxReferences.First(reference => reference.SyntaxTree == location.SourceTree)
                .GetSyntax(context.CancellationToken) is TypeDeclarationSyntax declaration
            && (hasValueRules || isDomainProject))
        {
            var metadata = fullMetadata.Value;
            var resolved = metadata.Compilation.GetSemanticModel(declaration.SyntaxTree)
                .GetDeclaredSymbol(declaration, context.CancellationToken)!;
            if (hasValueRules)
            {
                AnalyzeValues(context, resolved, location, isIdentifier, isValueObject, isEnumeration, isEvent, metadata);
            }

            if (isDomainProject)
            {
                var checksSealing = hasValueRules && !types.IsSynchronousCollection(type) && !types.IsCollectionView(type);
                DomainProjectConventions.Analyze(context, resolved, location, metadata.Types, metadata.Scalars,
                    checksSealing, isIdentifier, isEvent);
            }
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

    private static void AnalyzeValues(SymbolAnalysisContext context, INamedTypeSymbol type, Location location,
        bool isIdentifier, bool isValueObject, bool isEnumeration, bool isEvent, MetadataAnalysis metadata)
    {
        if (isValueObject || isEnumeration)
        {
            ValueDeclarationAnalysis.CheckValueProperties(context, type, location);
        }

        if (isIdentifier)
        {
            ValueDeclarationAnalysis.CheckIdentifier(context, type, location);
        }

        var rules = GetImmutabilityRules(type, isIdentifier, isValueObject, isEnumeration, isEvent);
        foreach (var rule in rules)
        {
            ImmutableStateAnalysis.ReportViolations(context, type, location, rule, metadata.Types, metadata.Scalars);
        }
    }

    private static IEnumerable<DiagnosticDescriptor> GetImmutabilityRules(INamedTypeSymbol type,
        bool isIdentifier, bool isValueObject, bool isEnumeration, bool isEvent)
    {
        if (isIdentifier)
        {
            yield return ArchitectureRules.ImmutableIdentifier;
        }

        if (!type.IsAbstract && isValueObject)
        {
            yield return ArchitectureRules.ImmutableValueObject;
        }

        if (!type.IsAbstract && isEnumeration)
        {
            yield return ArchitectureRules.ImmutableEnumeration;
        }

        if (isEvent)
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
