using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Analyzers.Declarations;
using PANiXiDA.Core.Domain.ValueObjects;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Declarations;

public sealed class PartialDeclarationAnalyzerTests
{
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(ValueObject).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    [Fact(DisplayName = "The analyzer ignores classes when the domain library is absent")]
    public async Task Analyze_WithoutDomainLibrary_ReportsNothing()
    {
        var diagnostics = await AnalyzeAsync("class Model : System.IDisposable { public void Dispose() { } }", includeDomain: false);

        Assert.Empty(diagnostics);
    }

    [Theory(DisplayName = "Value objects require partial declarations when their methods need generation")]
    [InlineData("", "", "Value")]
    [InlineData("public override string ToString() => Number.ToString();", "", "Value")]
    [InlineData("protected override System.Collections.Generic.IEnumerable<object> GetEqualityComponents() => [Number];", "", null)]
    [InlineData("protected override System.Collections.Generic.IEnumerable<object> GetEqualityComponents() => [Number];", "partial ", "Container")]
    [InlineData("""
        protected override System.Collections.Generic.IEnumerable<object> GetEqualityComponents() => [Number];
        public override string ToString() => Number.ToString();
        """, "partial ", null)]
    public async Task Analyze_ValueObject_ChecksDeclaredMethods(string members, string modifier, string? expectedType)
    {
        var diagnostics = await AnalyzeAsync($$"""
            using PANiXiDA.Core.Domain.ValueObjects;

            class Container
            {
                public {{modifier}}class Value : ValueObject
                {
                    public int Number { get; } = 1;
                    {{members}}
                }
            }
            """);

        AssertDiagnostic(diagnostics, "PDOMAIN201", expectedType);
    }

    [Theory(DisplayName = "The analyzer distinguishes inherited generated methods from manual implementations")]
    [InlineData("", null)]
    [InlineData("[System.Diagnostics.DebuggerStepThrough]", null)]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"OtherGenerator\", \"1.0\")]", null)]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(null!, \"1.0\")]", null)]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode]", null)]
    [InlineData("[System.CodeDom.Compiler.GeneratedCode(\"PANiXiDA.Core.Domain.Generators.ValueObjectGenerator\", \"1.0\")]", "Derived")]
    public async Task Analyze_ValueObjectWithInheritedMethods_RecognizesGeneratorMarker(string attribute, string? expectedType)
    {
        var diagnostics = await AnalyzeAsync($$"""
            using PANiXiDA.Core.Domain.ValueObjects;

            public class Base : ValueObject
            {
                {{attribute}}
                protected override System.Collections.Generic.IEnumerable<object> GetEqualityComponents() => [1];
                {{attribute}}
                public override string ToString() => "base";
            }

            public sealed class Derived : Base
            {
                public int Number { get; } = 2;
            }
            """);

        AssertDiagnostic(diagnostics, "PDOMAIN201", expectedType);
    }

    [Fact(DisplayName = "The analyzer flags derived types that still need abstract value object overrides")]
    public async Task Analyze_ValueObjectWithAbstractOverrides_ReportsOnlyDerivedType()
    {
        var diagnostics = await AnalyzeAsync("""
            using PANiXiDA.Core.Domain.ValueObjects;

            public abstract class Base : ValueObject
            {
                protected abstract override System.Collections.Generic.IEnumerable<object> GetEqualityComponents();
                public abstract override string ToString();
            }

            public sealed class Derived : Base
            {
                public int Number { get; } = 2;
            }
            """);

        AssertDiagnostic(diagnostics, "PDOMAIN201", "Derived");
    }

    [Theory(DisplayName = "Only the first declaration with a base list can report a missing partial modifier")]
    [InlineData("PDOMAIN201", "class Label : ValueObject", "class Label")]
    [InlineData("PDOMAIN301", "record struct Identifier(System.Guid Value) : IStronglyTypedId", "record struct Identifier")]
    public async Task Analyze_WithMultipleBaseLists_ReportsOnce(string rule, string declaration, string secondPart)
    {
        var diagnostics = await AnalyzeAsync($$"""
            using PANiXiDA.Core.Domain.Identifiers;
            using PANiXiDA.Core.Domain.ValueObjects;

            class Container
            {
                public partial {{declaration}}
                {
                    public string ToString<T>() => typeof(T).Name;
                    public string ToString(int count) => count.ToString();
                }
                public partial {{secondPart}} : System.IDisposable { public void Dispose() { } }
            }
            """);

        AssertDiagnostic(diagnostics, rule, "Container");
    }

    [Fact(DisplayName = "A second file with another base list does not duplicate the diagnostic")]
    public async Task Analyze_WithDeclarationsInDifferentFiles_ReportsAtMissingModifier()
    {
        var diagnostics = await AnalyzeAsync("""
            using PANiXiDA.Core.Domain.ValueObjects;

            partial class Container
            {
                public partial class Label : ValueObject { public int Number { get; } = 1; }
            }
            """, additionalSource: """
            class Container
            {
                public partial class Label : System.IDisposable { public void Dispose() { } }
            }
            """);

        AssertDiagnostic(diagnostics, "PDOMAIN201", "Container");
        Assert.Equal("AdditionalModel.cs", diagnostics[0].Location.GetLineSpan().Path);
    }

    [Theory(DisplayName = "The analyzer skips IDs with custom text and leaves file-local errors to the generator")]
    [InlineData("class", "public override string ToString() => Value.ToString();")]
    [InlineData("file partial class", "")]
    public async Task Analyze_IdentifierWithoutSafePartialFix_ReportsNothing(string container, string members)
    {
        var diagnostics = await AnalyzeAsync($$"""
            using PANiXiDA.Core.Domain.Identifiers;

            {{container}} Container
            {
                public partial record struct Identifier(System.Guid Value) : IStronglyTypedId { {{members}} }
            }
            """);

        Assert.Empty(diagnostics);
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string source, bool includeDomain = true, string? additionalSource = null)
    {
        var references = includeDomain ? References : References.Where(reference => reference.Display != typeof(ValueObject).Assembly.Location);
        var compilation = CSharpCompilation.Create("Model", [CSharpSyntaxTree.ParseText(source, path: "Model.cs")], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        if (additionalSource is not null)
        {
            compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(additionalSource, path: "AdditionalModel.cs"));
        }

        return await compilation.WithAnalyzers([new PartialDeclarationAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

    private static void AssertDiagnostic(ImmutableArray<Diagnostic> diagnostics, string rule, string? expectedType)
    {
        if (expectedType is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(rule, diagnostic.Id);
        Assert.Equal("PDomain", diagnostic.Descriptor.Category);
        var source = diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(expectedType, source.ToString(diagnostic.Location.SourceSpan));
    }
}
