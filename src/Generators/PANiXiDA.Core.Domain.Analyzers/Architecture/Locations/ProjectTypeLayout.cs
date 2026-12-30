using System.Globalization;

using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.Analyzers.Architecture.Declarations;

namespace PANiXiDA.Core.Domain.Analyzers.Architecture.Locations;

internal sealed class ProjectTypeLayout(string assemblyName, string projectDirectory)
{
    internal const string ProjectDirectoryOption = "build_property.ProjectDir";
    internal const string AbstractionsSegment = "Abstractions";
    internal const string ValueObjectsSegment = "ValueObjects";
    internal const string PoliciesSegment = "Policies";
    internal const string SpecificationsSegment = "Specifications";
    internal const string SourceExtension = ".cs";
    internal const string NamespaceMessage = "Type '{0}' must reside in namespace '{1}'.";
    internal const string FileMessage = "Type '{0}' must be declared in '{1}'.";

    private readonly string directoryPrefix = Normalize(projectDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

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

    internal string? GetProjectRelativePath(string sourcePath)
    {
        var path = Normalize(sourcePath);
        return path.StartsWith(directoryPrefix, StringComparison.Ordinal)
            ? path.Substring(directoryPrefix.Length)
            : null;
    }

    internal static Diagnostic CreateDiagnostic(DiagnosticDescriptor rule, ISymbol symbol, string message, params object[] arguments) =>
        Diagnostic.Create(rule, SourceDeclarations.GetSourceLocation(symbol),
            string.Format(CultureInfo.InvariantCulture, message, arguments));

    private static string Normalize(string path) => path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
}
