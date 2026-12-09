using System.Globalization;

using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class ProjectTypeLayout(string assemblyName, string projectDirectory)
{
    internal const string NamespaceMessage = "Type '{0}' must reside in namespace '{1}'.";
    internal const string FileMessage = "Type '{0}' must be declared in '{1}'.";

    private const string SourceExtension = ".cs";

    internal string NamespacePrefix { get; } = assemblyName + ".";

    internal string? GetRelativeFile(string typeNamespace, string typeName) =>
        typeNamespace.StartsWith(NamespacePrefix, StringComparison.Ordinal)
            ? Path.Combine(typeNamespace.Substring(NamespacePrefix.Length).Replace('.', Path.DirectorySeparatorChar),
                typeName + SourceExtension)
            : null;

    internal bool HasDeclaration(INamedTypeSymbol type, string relativeFile)
    {
        var expectedPath = Normalize(Path.Combine(projectDirectory, relativeFile));
        return type.DeclaringSyntaxReferences.Any(reference => Normalize(reference.SyntaxTree.FilePath) == expectedPath);
    }

    internal static Diagnostic CreateDiagnostic(DiagnosticDescriptor rule, ISymbol symbol, string message, params object[] arguments) =>
        Diagnostic.Create(rule, SourceDeclarations.GetSourceLocation(symbol),
            string.Format(CultureInfo.InvariantCulture, message, arguments));

    private static string Normalize(string path) => path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
}
