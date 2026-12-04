using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture;

internal sealed class DeclarationAnalysis(CSharpCompilation compilation, ArchitectureTypes types)
{
    private readonly Lazy<MetadataAnalysis> fullMetadata = new(() => new MetadataAnalysis(compilation));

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
        if (isIdentifier || isValueObject || isEnumeration || isEvent)
        {
            AnalyzeValues(context, type, location, isIdentifier, isValueObject, isEnumeration, isEvent);
        }

        if (type is { TypeKind: TypeKind.Class, IsAbstract: false } && types.IsEntity(type))
        {
            SignatureAnalysis.AnalyzeEntityMethods(context, type, types);
        }

        if (type.TypeKind == TypeKind.Interface && types.IsRepository(type))
        {
            SignatureAnalysis.AnalyzeRepositoryMethods(context, type, types);
        }
    }

    internal static Location LocationFor(ISymbol member, Location fallback) => GetAuthorLocation(member) ?? fallback;

    internal static Location? GetAuthorLocation(ISymbol member)
    {
        foreach (var location in member.Locations)
        {
            if (DomainArchitectureAnalyzer.IsAuthorSource(location))
            {
                return location;
            }
        }

        return null;
    }

    private void AnalyzeValues(SymbolAnalysisContext context, INamedTypeSymbol type, Location location,
        bool isIdentifier, bool isValueObject, bool isEnumeration, bool isEvent)
    {
        var metadata = fullMetadata.Value;
        var declaration = type.DeclaringSyntaxReferences.First(reference => reference.SyntaxTree == location.SourceTree);
        var resolved = (INamedTypeSymbol)metadata.Compilation.GetSemanticModel(declaration.SyntaxTree)
            .GetDeclaredSymbol((TypeDeclarationSyntax)declaration.GetSyntax(context.CancellationToken), context.CancellationToken)!;

        if (isValueObject || isEnumeration)
        {
            ValueDeclarationAnalysis.CheckValueProperties(context, resolved, location);
        }

        if (isIdentifier)
        {
            ValueDeclarationAnalysis.CheckIdentifier(context, resolved, location);
        }

        var rules = GetImmutabilityRules(type, isIdentifier, isValueObject, isEnumeration, isEvent);
        foreach (var rule in rules)
        {
            ImmutableStateAnalysis.ReportViolations(context, resolved, location, rule, metadata.Types, metadata.Scalars);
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
