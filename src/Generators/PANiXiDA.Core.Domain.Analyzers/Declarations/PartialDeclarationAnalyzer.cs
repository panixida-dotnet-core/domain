using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using PANiXiDA.Core.Domain.Shared.Diagnostics;
using PANiXiDA.Core.Domain.Shared.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Declarations;

/// <summary>
/// Reports the missing partial declarations required by domain source generation.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PartialDeclarationAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [DomainDiagnostics.EnumerationPartialRequired, DomainDiagnostics.ValueObjectPartialRequired, DomainDiagnostics.StronglyTypedIdPartialRequired];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeClass, SyntaxKind.ClassDeclaration);
        context.RegisterSyntaxNodeAction(AnalyzeIdentifier, SyntaxKind.StructDeclaration, SyntaxKind.RecordStructDeclaration);
    }

    private static void AnalyzeClass(SyntaxNodeAnalysisContext context)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (declaration.BaseList is null)
        {
            return;
        }

        Report(context, EnumerationTarget.Find(declaration, context.SemanticModel, context.CancellationToken),
            DomainDiagnostics.EnumerationPartialRequired);
        Report(context, ValueObjectTarget.Find(declaration, context.SemanticModel, context.CancellationToken)?.Type,
            DomainDiagnostics.ValueObjectPartialRequired);
    }

    private static void AnalyzeIdentifier(SyntaxNodeAnalysisContext context)
    {
        var declaration = (TypeDeclarationSyntax)context.Node;
        if (declaration.BaseList is not null && declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(context, StronglyTypedIdTarget.Find(declaration, context.SemanticModel, context.CancellationToken)?.Type,
                DomainDiagnostics.StronglyTypedIdPartialRequired);
        }
    }

    private static void Report(SyntaxNodeAnalysisContext context, INamedTypeSymbol? type, DiagnosticDescriptor partialRequired)
    {
        if (type is not null && TypeDeclarationValidator.Validate(type, context.CancellationToken)
            is { IsFileLocal: false } error)
        {
            context.ReportDiagnostic(Diagnostic.Create(partialRequired, error.Location, error.TypeName));
        }
    }
}
