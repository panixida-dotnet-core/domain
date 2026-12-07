using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Architecture;
using PANiXiDA.Core.Domain.Analyzers.Architecture.Conventions;
using PANiXiDA.Core.Domain.Identifiers;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string Imports = """
        using System;
        using System.Collections;
        using System.Collections.Generic;
        using System.Collections.Frozen;
        using System.Collections.Immutable;
        using System.Collections.ObjectModel;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using PANiXiDA.Core.Domain.Abstractions;
        using PANiXiDA.Core.Domain.AggregateRoots;
        using PANiXiDA.Core.Domain.DomainEvents;
        using PANiXiDA.Core.Domain.Entities;
        using PANiXiDA.Core.Domain.Enumerations;
        using PANiXiDA.Core.Domain.Identifiers;
        using PANiXiDA.Core.Domain.ValueObjects;
        """;

    private const string ValueObjectEquality = "protected override IEnumerable<object?> GetEqualityComponents() => [];";

    private const string Identifier = """
        public readonly partial record struct Id : IStronglyTypedId
        {
            public Guid Value { get; }

            private Id(Guid value) => Value = value;

            public static Id New() => new(Guid.NewGuid());
        }
        """;

    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(IStronglyTypedId).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    private static CSharpCompilation CreateCompilation(string source, string assemblyName = "ArchitectureTests",
        string path = "Consumer.cs", IEnumerable<MetadataReference>? references = null) =>
        CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(source, path: path)],
            references ?? References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(CSharpCompilation compilation, bool checkCompilation = true,
        AnalyzerOptions? options = null)
    {
        var token = TestContext.Current.CancellationToken;
        if (checkCompilation)
        {
            Assert.DoesNotContain(compilation.GetDiagnostics(token), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        }

        var analysis = await compilation.WithAnalyzers([new DomainArchitectureAnalyzer(), new DomainProjectConventionAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(token);
        Assert.All(analysis, diagnostic => Assert.Equal("PDomain", diagnostic.Descriptor.Category));
        return analysis;
    }

    private static async Task CheckRuleAsync(string source, string rule, bool reports)
    {
        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source));

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == rule));
    }

    private static PortableExecutableReference EmitReference(string source, IEnumerable<MetadataReference>? references = null,
        string assemblyName = "StateLibrary")
    {
        using var stream = new MemoryStream();
        var result = CreateCompilation(source, assemblyName, references: references)
            .Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }
}
