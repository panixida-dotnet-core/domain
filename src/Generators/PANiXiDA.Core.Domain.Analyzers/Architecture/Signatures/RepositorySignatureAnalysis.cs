using System.Collections.Concurrent;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Signatures;

internal sealed class RepositorySignatureAnalysis(Compilation compilation, ArchitectureTypes types)
{
    private const string ReturnType = "return type";
    private const string Parameter = "parameter";

    private readonly ConcurrentDictionary<INamedTypeSymbol, (Location Location, List<IMethodSymbol> Methods)> repositories =
        new(SymbolEqualityComparer.Default);
    private readonly RepositorySignatureTypes contracts = new(compilation, types);

    internal void AnalyzeDeclaredMethods(SymbolAnalysisContext context, INamedTypeSymbol type, Location repositoryLocation)
    {
        var methods = new List<IMethodSymbol>();
        foreach (var method in GetPublicInstanceMethods(type))
        {
            var location = DeclarationAnalysis.GetAuthorLocation(method.AssociatedSymbol ?? method);
            if (location is not null)
            {
                methods.Add(method);
                AnalyzeMethod(context.ReportDiagnostic, method, location, inherited: false);
            }
        }

        repositories.TryAdd(type, (repositoryLocation, methods));
    }

    internal void Analyze(CompilationAnalysisContext context)
    {
        foreach (var repository in repositories)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            AnalyzeInheritedMethods(context.ReportDiagnostic, repository.Key, repository.Value.Location, repository.Value.Methods);
        }
    }

    private void AnalyzeInheritedMethods(Action<Diagnostic> report, INamedTypeSymbol type, Location repositoryLocation,
        List<IMethodSymbol> methods)
    {
        foreach (var contract in types.GetClosedRepositoryContracts(type).Where(contract => !HasSourceRepositoryWithContract(type, contract)))
        {
            foreach (var method in GetPublicInstanceMethods(contract).Where(candidate => !methods.Any(method => HasSameSignature(method, candidate))))
            {
                methods.Add(method);
                AnalyzeMethod(report, method, repositoryLocation, inherited: true);
            }
        }
    }

    private static bool HasSameSignature(IMethodSymbol left, IMethodSymbol right)
    {
        if (left.Name != right.Name || left.Arity != right.Arity || left.RefKind != right.RefKind
            || left.Parameters.Length != right.Parameters.Length)
        {
            return false;
        }

        var candidate = right.IsGenericMethod ? right.Construct([.. left.TypeArguments]) : right;
        return SymbolEqualityComparer.Default.Equals(left.ReturnType, candidate.ReturnType)
            && left.Parameters.Zip(candidate.Parameters, (first, second) =>
                first.RefKind == second.RefKind && SymbolEqualityComparer.Default.Equals(first.Type, second.Type)).All(equal => equal);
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

        foreach (var parameter in method.Parameters.Where(parameter =>
            IsNewViolation(parameter.Type, checkedDeclaration?.Parameters[parameter.Ordinal].Type)))
        {
            var parameterLocation = inherited ? location : DeclarationAnalysis.LocationFor(parameter, location);
            report(Diagnostic.Create(ArchitectureRules.RepositorySignature, parameterLocation,
                method, parameter.Type, Parameter));
        }
    }

    private bool IsNewViolation(ITypeSymbol type, ITypeSymbol? previouslyCheckedType) =>
        !contracts.IsAllowed(type) && (previouslyCheckedType is null || contracts.IsAllowed(previouslyCheckedType));
}
