using System.Collections.Concurrent;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class IdentifierLocationAnalysis(ArchitectureTypes types, ProjectTypeLayout layout)
{
    private const string IdentifierSuffix = "Id";
    private const string MissingIdentifierMessage = "Domain owner '{0}' must have an identifier defined by Entity<TId>.";
    private const string IdentifierNameMessage = "Identifier '{0}' for '{1}' must be named '{2}'.";
    private const string IdentifierContractMessage = "Identifier '{0}' for '{1}' must implement IStronglyTypedId.";
    private const string ExternalNameMessage = "Identifier '{0}' must be named after the domain owner it identifies and end in 'Id'.";
    private const string ExternalUseMessage = "Identifier '{0}' must be used by a public property or method parameter of an aggregate root or entity in this module.";
    private const string OwnerNamespaceMessage = "Identifier '{0}' must be placed next to its owner in a namespace under '{1}'.";

    private readonly ConcurrentBag<INamedTypeSymbol> owners = [];
    private readonly ConcurrentBag<INamedTypeSymbol> identifiers = [];

    internal void Collect(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type is { TypeKind: TypeKind.Class, IsAbstract: false } && types.IsEntity(type))
        {
            owners.Add(type);
        }

        if (type.TypeKind != TypeKind.Interface && types.IsIdentifier(type))
        {
            identifiers.Add(type);
        }
    }

    internal void Analyze(CompilationAnalysisContext context)
    {
        var owned = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var owner in owners)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (types.GetOwnerIdentifier(owner) is not INamedTypeSymbol identifier)
            {
                Report(context, owner, MissingIdentifierMessage, owner);
                continue;
            }

            owned.Add(identifier);
            CheckOwnerIdentifier(context, owner, identifier);
        }

        var external = identifiers.Where(identifier => !owned.Contains(identifier)).ToArray();
        if (external.Length == 0)
        {
            return;
        }

        var used = IdentifierUses.GetTypes(owners, context.CancellationToken);
        foreach (var identifier in external)
        {
            CheckExternalIdentifier(context, identifier, used);
        }
    }

    private void CheckOwnerIdentifier(CompilationAnalysisContext context, INamedTypeSymbol owner, INamedTypeSymbol identifier)
    {
        ISymbol diagnosticSymbol = SourceDeclarations.GetSourceLocation(identifier) is null ? owner : identifier;
        var expectedName = owner.MetadataName + IdentifierSuffix;
        if (identifier.MetadataName != expectedName)
        {
            Report(context, diagnosticSymbol, IdentifierNameMessage, identifier, owner, expectedName);
        }

        if (!types.IsIdentifier(identifier))
        {
            Report(context, diagnosticSymbol, IdentifierContractMessage, identifier, owner);
        }

        CheckLocation(context, identifier, diagnosticSymbol, owner.ContainingNamespace!.ToDisplayString());
    }

    private void CheckExternalIdentifier(CompilationAnalysisContext context, INamedTypeSymbol identifier, HashSet<ITypeSymbol> used)
    {
        var name = identifier.MetadataName;
        if (name.Length <= IdentifierSuffix.Length || !name.EndsWith(IdentifierSuffix, StringComparison.Ordinal))
        {
            Report(context, identifier, ExternalNameMessage, identifier);
        }
        else
        {
            var ownerName = name.Substring(0, name.Length - IdentifierSuffix.Length);
            CheckLocation(context, identifier, identifier, layout.NamespacePrefix + EnglishPluralizer.Pluralize(ownerName));
        }

        if (!used.Contains(identifier))
        {
            Report(context, identifier, ExternalUseMessage, identifier);
        }
    }

    private void CheckLocation(CompilationAnalysisContext context, INamedTypeSymbol identifier, ISymbol diagnosticSymbol, string expectedNamespace)
    {
        if (identifier.ContainingNamespace!.ToDisplayString() != expectedNamespace)
        {
            Report(context, diagnosticSymbol, ProjectTypeLayout.NamespaceMessage, identifier, expectedNamespace);
        }

        var relativeFile = layout.GetRelativeFile(expectedNamespace, identifier.Name);
        if (relativeFile is null)
        {
            Report(context, diagnosticSymbol, OwnerNamespaceMessage, identifier, layout.NamespacePrefix);
        }
        else if (!layout.HasDeclaration(identifier, relativeFile))
        {
            Report(context, diagnosticSymbol, ProjectTypeLayout.FileMessage, identifier, relativeFile);
        }
    }

    private static void Report(CompilationAnalysisContext context, ISymbol symbol, string message, params object[] arguments) =>
        context.ReportDiagnostic(ProjectTypeLayout.CreateDiagnostic(DomainTypeLocationRules.Identifier, symbol, message, arguments));
}
