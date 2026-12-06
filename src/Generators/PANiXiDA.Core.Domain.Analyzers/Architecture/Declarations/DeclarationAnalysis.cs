using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Immutability;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

internal sealed class DeclarationAnalysis(CSharpCompilation compilation, ArchitectureTypes types, RepositorySignatureAnalysis repositories)
{
    private readonly Lazy<ArchitectureMetadata> fullMetadata = new(() => new ArchitectureMetadata(compilation));

    internal void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var location = SourceDeclarations.GetAuthoredLocation(context, type);
        if (location is null)
        {
            return;
        }

        var values = DomainValueKinds.Classify(type, types);
        if (values.HasRules)
        {
            var declaration = type.DeclaringSyntaxReferences.First(reference => reference.SyntaxTree == location.SourceTree);
            var metadata = fullMetadata.Value;
            AnalyzeValues(context, metadata.ResolveType(declaration, context.CancellationToken), location, values, metadata);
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
        DomainValueKinds values, ArchitectureMetadata metadata)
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
}
