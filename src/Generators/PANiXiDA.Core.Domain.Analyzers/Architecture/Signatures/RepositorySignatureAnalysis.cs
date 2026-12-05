using System.Collections.Concurrent;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

internal sealed class RepositorySignatureAnalysis(Compilation compilation, ArchitectureTypes types)
{
    private const string ReturnType = "return type";
    private const string Parameter = "parameter";

    private static readonly SymbolDisplayFormat SignatureFormat = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeRef,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut);

    private readonly ConcurrentDictionary<INamedTypeSymbol, (Location Location, HashSet<string> Signatures)> repositories =
        new(SymbolEqualityComparer.Default);
    private readonly RepositorySignatureTypes contracts = new(compilation, types);

    internal void AnalyzeDeclaredMethods(SymbolAnalysisContext context, INamedTypeSymbol type, Location repositoryLocation)
    {
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in GetPublicInstanceMethods(type))
        {
            var location = DeclarationAnalysis.GetAuthorLocation(method.AssociatedSymbol ?? method);
            if (location is not null)
            {
                signatures.Add(method.ToDisplayString(SignatureFormat));
                AnalyzeMethod(context.ReportDiagnostic, method, location, inherited: false);
            }
        }

        repositories.TryAdd(type, (repositoryLocation, signatures));
    }

    internal void Analyze(CompilationAnalysisContext context)
    {
        foreach (var repository in repositories)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            AnalyzeInheritedMethods(context.ReportDiagnostic, repository.Key, repository.Value.Location, repository.Value.Signatures);
        }
    }

    private void AnalyzeInheritedMethods(Action<Diagnostic> report, INamedTypeSymbol type, Location repositoryLocation, HashSet<string> signatures)
    {
        foreach (var contract in types.GetClosedRepositoryContracts(type))
        {
            if (HasSourceRepositoryWithContract(type, contract))
            {
                continue;
            }

            foreach (var method in GetPublicInstanceMethods(contract))
            {
                if (signatures.Add(method.ToDisplayString(SignatureFormat)))
                {
                    AnalyzeMethod(report, method, repositoryLocation, inherited: true);
                }
            }
        }
    }

    private static IEnumerable<IMethodSymbol> GetPublicInstanceMethods(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IMethodSymbol>().Where(method => !method.IsStatic && method.DeclaredAccessibility == Accessibility.Public);

    private bool HasSourceRepositoryWithContract(INamedTypeSymbol type, INamedTypeSymbol contract) =>
        type.AllInterfaces.Select(candidate => candidate.OriginalDefinition).Any(candidate =>
            candidate.AllInterfaces.Contains(contract, SymbolEqualityComparer.Default)
            && repositories.ContainsKey(candidate));

    private void AnalyzeMethod(Action<Diagnostic> report, IMethodSymbol method,
        Location location, bool inherited)
    {
        var declaration = method.OriginalDefinition;
        var checkedDeclaration = inherited && repositories.ContainsKey(declaration.ContainingType)
            && DeclarationAnalysis.GetAuthorLocation(declaration.AssociatedSymbol ?? declaration) is not null
            ? declaration
            : null;

        if (IsNewViolation(method.ReturnType, checkedDeclaration?.ReturnType))
        {
            report(Diagnostic.Create(ArchitectureRules.RepositorySignature, location,
                method, method.ReturnType, ReturnType));
        }

        foreach (var parameter in method.Parameters)
        {
            if (IsNewViolation(parameter.Type, checkedDeclaration?.Parameters[parameter.Ordinal].Type))
            {
                var parameterLocation = inherited ? location : DeclarationAnalysis.LocationFor(parameter, location);
                report(Diagnostic.Create(ArchitectureRules.RepositorySignature, parameterLocation,
                    method, parameter.Type, Parameter));
            }
        }
    }

    private bool IsNewViolation(ITypeSymbol type, ITypeSymbol? previouslyCheckedType) =>
        !contracts.IsAllowed(type) && (previouslyCheckedType is null || contracts.IsAllowed(previouslyCheckedType));
}
