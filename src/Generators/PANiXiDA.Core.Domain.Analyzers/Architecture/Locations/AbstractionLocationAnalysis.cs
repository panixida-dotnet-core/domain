using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class AbstractionLocationAnalysis(ProjectTypeLayout layout)
{
    private const string BuildOutputDirectory = "bin";
    private const string IntermediateOutputDirectory = "obj";
    private const string NamespaceMessage = "Type '{0}' in an Abstractions folder must use an Abstractions namespace";
    private const string NamespacePrefixMessage = "Namespace '{0}' for '{1}' must start with '{2}'";
    private const string EmptyFileMessage = "Source file '{0}' must declare an abstraction";

    internal void Analyze(SemanticModelAnalysisContext context)
    {
        var tree = context.SemanticModel.SyntaxTree;
        var filePath = tree.FilePath;
        if (!Path.IsPathRooted(filePath)
            || !string.Equals(Path.GetExtension(filePath), ProjectTypeLayout.SourceExtension, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var relativeFile = layout.GetProjectRelativePath(filePath);
        var directories = GetDirectories(relativeFile ?? filePath);
        if (directories.Contains(BuildOutputDirectory, StringComparer.OrdinalIgnoreCase)
            || directories.Contains(IntermediateOutputDirectory, StringComparer.OrdinalIgnoreCase)
            || directories.Contains(SourceDeclarations.GeneratedDirectory, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        var inAbstractionsFolder = relativeFile is not null
            && directories.Contains(ProjectTypeLayout.AbstractionsSegment, StringComparer.OrdinalIgnoreCase);
        var root = tree.GetRoot(context.CancellationToken);
        var declarations = root.DescendantNodes(static node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
            .Where(static node => node is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);

        var hasDeclarations = false;
        foreach (var declaration in declarations)
        {
            hasDeclarations = true;
            var inAbstractionsNamespace = HasAbstractionsNamespace(declaration);
            if (!inAbstractionsFolder && !inAbstractionsNamespace)
            {
                continue;
            }

            if (context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken) is INamedTypeSymbol type)
            {
                CheckDeclaration(context, type, declaration, relativeFile, inAbstractionsNamespace);
            }
        }

        if (inAbstractionsFolder && !hasDeclarations)
        {
            Report(context, Location.Create(tree, new TextSpan(0, 0)), EmptyFileMessage, relativeFile!);
        }
    }

    private void CheckDeclaration(SemanticModelAnalysisContext context, INamedTypeSymbol type,
        SyntaxNode declaration, string? relativeFile, bool inAbstractionsNamespace)
    {
        var location = declaration is BaseTypeDeclarationSyntax named
            ? named.Identifier.GetLocation()
            : ((DelegateDeclarationSyntax)declaration).Identifier.GetLocation();

        if (!inAbstractionsNamespace)
        {
            if (!AbstractionKindAnalysis.IsAllowed(type))
            {
                context.ReportDiagnostic(AbstractionKindAnalysis.CreateDiagnostic(type, location));
            }

            Report(context, location, NamespaceMessage, type);
            return;
        }

        var typeNamespace = type.ContainingNamespace!.ToDisplayString();
        var expectedFile = layout.GetRelativeFile(typeNamespace, type.Name);
        if (expectedFile is null)
        {
            Report(context, location, NamespacePrefixMessage, typeNamespace, type, layout.NamespacePrefix);
        }
        else if (relativeFile != expectedFile)
        {
            Report(context, location, ProjectTypeLayout.FileMessage, type, expectedFile);
        }
    }

    private static bool HasAbstractionsNamespace(SyntaxNode declaration) =>
        declaration.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Any(scope =>
            scope.Name.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                .Any(segment => segment.Identifier.ValueText == ProjectTypeLayout.AbstractionsSegment));

    private static string[] GetDirectories(string path) =>
        Path.GetDirectoryName(path)!.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    private static void Report(SemanticModelAnalysisContext context, Location location, string message, params object[] arguments) =>
        context.ReportDiagnostic(Diagnostic.Create(DomainTypeLocationRules.Abstraction,
            location, string.Format(CultureInfo.InvariantCulture, message, arguments)));
}
