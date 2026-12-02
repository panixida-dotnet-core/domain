using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace PANiXiDA.Core.Domain.SourceGenerators.Infrastructure;

internal readonly record struct GenerationResult
{
    public string HintName { get; }
    public string Source { get; }
    public string? ErrorType { get; }
    public string? DiagnosticId { get; }
    public Location? Location { get; }

    private GenerationResult(
        string hintName,
        string source,
        string? errorType,
        string? diagnosticId,
        Location? location)
    {
        HintName = hintName;
        Source = source;
        ErrorType = errorType;
        DiagnosticId = diagnosticId;
        Location = location;
    }

    public static GenerationResult Success(
        string hintName,
        string source)
    {
        return new GenerationResult(
            hintName,
            source,
            null,
            null,
            null);
    }

    public static GenerationResult Error(
        string typeName,
        string diagnosticId,
        Location location)
    {
        return new GenerationResult(
            string.Empty,
            string.Empty,
            typeName,
            diagnosticId,
            location);
    }

    public void Emit(
        SourceProductionContext context,
        DiagnosticDescriptor descriptor)
    {
        if (ErrorType is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(descriptor, Location, ErrorType));
            return;
        }

        context.AddSource(HintName, SourceText.From(Source, Encoding.UTF8));
    }
}
