using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.SourceGenerators.Enumerations;
using PANiXiDA.Core.Domain.SourceGenerators.Identifiers;
using PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;
using PANiXiDA.Core.Domain.SourceGenerators.ValueObjects;

namespace PANiXiDA.Core.Domain.Analyzers.Declarations;

/// <summary>
/// Reports the missing partial declarations required by domain source generation.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PartialDeclarationAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [EnumerationGenerator.PartialRequired, ValueObjectGenerator.PartialRequired, StronglyTypedIdGenerator.PartialRequired];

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

        Report(context, EnumerationGenerator.FindTarget(declaration, context.SemanticModel, context.CancellationToken),
            EnumerationGenerator.PartialRequired, EnumerationGenerator.FileLocalUnsupported);
        Report(context, ValueObjectGenerator.FindTarget(declaration, context.SemanticModel, context.CancellationToken)?.Type,
            ValueObjectGenerator.PartialRequired, ValueObjectGenerator.FileLocalUnsupported);
    }

    private static void AnalyzeIdentifier(SyntaxNodeAnalysisContext context)
    {
        var declaration = (TypeDeclarationSyntax)context.Node;
        if (declaration.BaseList is not null && declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(context, StronglyTypedIdGenerator.FindTarget(declaration, context.SemanticModel, context.CancellationToken)?.Type,
                StronglyTypedIdGenerator.PartialRequired, StronglyTypedIdGenerator.FileLocalUnsupported);
        }
    }

    private static void Report(SyntaxNodeAnalysisContext context, INamedTypeSymbol? type, DiagnosticDescriptor partialRequired,
        DiagnosticDescriptor fileLocalUnsupported)
    {
        if (type is not null && TypeDeclarationValidator.Validate(type, partialRequired, fileLocalUnsupported, context.CancellationToken)
            is { } error && error.DiagnosticId == partialRequired.Id)
        {
            context.ReportDiagnostic(Diagnostic.Create(partialRequired, error.Location, error.ErrorType));
        }
    }
}
