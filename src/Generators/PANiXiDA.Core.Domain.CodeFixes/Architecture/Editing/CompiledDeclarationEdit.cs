using System.Globalization;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace PANiXiDA.Core.Domain.CodeFixes.Architecture.Editing;

internal static class CompiledDeclarationEdit
{
    internal static async Task<Document?> TryCreateAsync(Document document, SyntaxNode replacement, CancellationToken token)
    {
        var changed = document.WithSyntaxRoot(replacement);
        var updated = (await changed.Project.GetCompilationAsync(token).ConfigureAwait(false))!;
        var errors = GetErrors(updated, token).ToArray();
        if (errors.Length == 0)
        {
            return changed;
        }

        var original = (await document.Project.GetCompilationAsync(token).ConfigureAwait(false))!;
        var originalCounts = GetErrors(original, token).GroupBy(error => error)
            .ToDictionary(group => group.Key, group => group.Count());

        foreach (var error in errors)
        {
            if (!originalCounts.TryGetValue(error, out var count) || count == 0)
            {
                return null;
            }

            originalCounts[error] = count - 1;
        }

        return changed;
    }

    internal static void RegisterCodeFixFromCandidate(this CodeFixContext context, string title, Document? document, Diagnostic diagnostic)
    {
        if (document is not null)
        {
            context.RegisterCodeFix(CodeAction.Create(title, _ => Task.FromResult(document), title), diagnostic);
        }
    }

    private static IEnumerable<(string Id, string? File, string Message)> GetErrors(Compilation compilation, CancellationToken token) =>
        compilation.GetDiagnostics(token).Where(item => item.Severity == DiagnosticSeverity.Error)
            .Select(item => (item.Id, item.Location.SourceTree?.FilePath, item.GetMessage(CultureInfo.InvariantCulture)));
}
