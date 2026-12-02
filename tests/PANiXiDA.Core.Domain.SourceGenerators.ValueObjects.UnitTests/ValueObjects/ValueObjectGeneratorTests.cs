using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

using PANiXiDA.Core.Domain.Generators.ValueObjects;
using PANiXiDA.Core.Domain.ValueObjects;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects.UnitTests.ValueObjects;

public sealed partial class ValueObjectGeneratorTests
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(ValueObject).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    [Fact(DisplayName = "Generator ignores a same-named value object from an extern-alias-only assembly")]
    public void Generate_WithForeignValueObject_DoesNotEmitSource()
    {
        var foreignCompilation = CreateCompilation("""
            namespace PANiXiDA.Core.Domain.ValueObjects;
            public abstract class ValueObject;
            """).WithAssemblyName("ForeignDomain");
        using var stream = new MemoryStream();
        foreignCompilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success.Should().BeTrue();
        var compilation = CreateCompilation("""
            extern alias foreign;
            public sealed partial class Value : foreign::PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public string Text { get; } = "test";
            }
            """).AddReferences(MetadataReference.CreateFromImage(stream.ToArray()).WithAliases(["foreign"]));

        var (result, output) = Generate(compilation);

        result.Diagnostics.Should().BeEmpty();
        result.Results.Single().GeneratedSources.Should().BeEmpty();
        AssertCompiles(output);
    }

    [Fact(DisplayName = "Generator handles compilations without ValueObject")]
    public void Generate_WithoutValueObjectReference_DoesNotEmitSource()
    {
        var compilation = CreateCompilation("public class Unrelated : System.Exception;")
            .WithReferences(References.Where(reference => reference.Display != typeof(ValueObject).Assembly.Location));

        var (result, output) = Generate(compilation);

        result.Diagnostics.Should().BeEmpty();
        result.Results.Single().GeneratedSources.Should().BeEmpty();
        AssertCompiles(output);
    }

    [Theory(DisplayName = "Generated text requires only equality components from the base value object")]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_WithoutBaseFormattingHelper_EmitsCompilableOverrides(bool manualEquality)
    {
        string equality = manualEquality
            ? "protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => [Value.Trim()];"
            : string.Empty;
        var compilation = CreateCompilation($$"""
            namespace PANiXiDA.Core.Domain.ValueObjects
            {
                public abstract class ValueObject
                {
                    protected abstract System.Collections.Generic.IEnumerable<object?> GetEqualityComponents();
                }
            }

            public sealed partial class Email(string value) : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public string Value { get; } = value;
                {{equality}}
            }
            """).WithReferences(References.Where(reference => reference.Display != typeof(ValueObject).Assembly.Location));

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        result.Results.Single().GeneratedSources.Should().ContainSingle();
        output.GetTypeByMetadataName("Email")!.GetMembers("ToString").Should().ContainSingle();
    }

    [Theory(DisplayName = "Generator preserves each manually declared method independently")]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Generate_WithManualMethods_EmitsOnlyMissingOverrides(bool manualEquality, bool manualToString)
    {
        string equality = manualEquality
            ? "protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => [Value];"
            : string.Empty;
        string toString = manualToString ? "public override string ToString() => Value;" : string.Empty;
        var compilation = CreateCompilation($$"""
            public sealed partial class Email(string value) : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public string Value { get; } = value;
                {{equality}}
                {{toString}}
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        var sources = result.Results.Single().GeneratedSources;
        if (manualEquality && manualToString)
        {
            sources.Should().BeEmpty();
            return;
        }

        var generated = sources.Should().ContainSingle().Subject;
        var methodNames = generated.SyntaxTree.GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes().OfType<MethodDeclarationSyntax>().Select(method => method.Identifier.ValueText).ToArray();
        methodNames.Contains("GetEqualityComponents").Should().Be(!manualEquality);
        methodNames.Contains("ToString").Should().Be(!manualToString);
        string source = generated.SourceText.ToString();
        source.Should().NotContain("System.Reflection").And.NotContain("GetProperties");
    }

    [Theory(DisplayName = "Generator supports nested generic value objects and escaped names")]
    [InlineData("partial class")]
    [InlineData("static partial class")]
    [InlineData("partial struct")]
    [InlineData("readonly partial struct")]
    [InlineData("ref partial struct")]
    [InlineData("partial record")]
    [InlineData("partial record struct")]
    [InlineData("partial interface")]
    public void Generate_WithNestedTypes_EmitsCompilableOverrides(string kind)
    {
        var compilation = CreateCompilation($$"""
            namespace @event;
            public {{kind}} Container<T> where T : class
            {
                private sealed partial class @class(T value) : PANiXiDA.Core.Domain.ValueObjects.ValueObject
                {
                    public T @default { get; } = value;
                }
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().Contain("yield return this.@default;");
    }

    [Theory(DisplayName = "Generator reports actionable errors instead of inferring empty equality")]
    [InlineData("public class Value", "public int Number { get; } = 1;", "PDOMAIN201", "Value")]
    [InlineData("file partial class Value", "public int Number { get; } = 1;", "PDOMAIN202", "Value")]
    [InlineData("public class Container { public partial class Value", "public int Number { get; } = 1;", "PDOMAIN201", "Container")]
    [InlineData("file partial class Container { public partial class Value", "public int Number { get; } = 1;", "PDOMAIN202", "Container")]
    [InlineData("public partial class Value", "public int Number => 1;", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public int Number { get; set; }", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public static int Number { get; } = 1;", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public int this[int index] => index;", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "private int Number { get; } = 1;", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public int Number { private get; init; }", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public int Number { set { } }", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public int Number { get { return 1; } }", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public int Number { get => 1; }", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "public partial int Number { get; } public partial int Number => 1;", "PDOMAIN203", "Value")]
    [InlineData("public partial class Value", "", "PDOMAIN203", "Value")]
    public void Generate_WithUnsupportedDeclaration_ReportsDiagnostic(string declaration, string members, string id, string typeName)
    {
        string source = declaration + " : PANiXiDA.Core.Domain.ValueObjects.ValueObject { " + members + " }"
            + (typeName == "Container" ? " }" : string.Empty);

        var (result, _) = Generate(CreateCompilation(source));

        var diagnostic = result.Diagnostics.Should().ContainSingle().Subject;
        diagnostic.Id.Should().Be(id);
        diagnostic.Descriptor.Category.Should().Be("PDomain");
        diagnostic.GetMessage().Should().Contain(typeName);
        diagnostic.Location.GetLineSpan().Path.Should().Be("Source0.cs");
        result.Results.Single().GeneratedSources.Should().BeEmpty();
    }

    [Theory(DisplayName = "Implemented partial properties with computed getters are excluded from generated equality and text")]
    [InlineData("=> throw new System.InvalidOperationException();")]
    [InlineData("{ get => throw new System.InvalidOperationException(); }")]
    [InlineData("{ get { throw new System.InvalidOperationException(); } }")]
    public void Generate_WithImplementedPartialProperty_ExcludesComputedGetter(string implementation)
    {
        var compilation = CreateCompilation("""
            public sealed partial class Value : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public int Stored { get; } = 1;
                public partial int Computed { get; }
            }
            """, $$"""
            public sealed partial class Value
            {
                public partial int Computed {{implementation}}
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().Contain("yield return this.@Stored;").And.NotContain("Computed");
    }

    [Fact(DisplayName = "Existing non-partial value objects and abstract bases need no migration")]
    public void Generate_WithManualNonPartialAndUnrelatedTypes_DoesNotEmitSource()
    {
        var compilation = CreateCompilation("""
            public class Unrelated : System.Exception { }
            public abstract class AbstractValue : PANiXiDA.Core.Domain.ValueObjects.ValueObject { }
            public sealed class ManualValue : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => [];
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        result.Results.Single().GeneratedSources.Should().BeEmpty();
    }

    [Fact(DisplayName = "Generator combines partial declarations and ignores method overloads")]
    public void Generate_WithMultiplePartsAndOverloads_EmitsOneCompleteType()
    {
        var compilation = CreateCompilation("""
            public sealed partial class Value : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public int First { get; } = 1;
                public string ToString(string prefix) => prefix;
                public string ToString<T>() => typeof(T).Name;
                public object GetEqualityComponents(int count) => count;
            }
            """, """
            public sealed partial class Value : System.IDisposable
            {
                public string Second { get; } = "second";
                public void Dispose() { }
            }
            """);

        var (result, output) = Generate(compilation);

        AssertCompiles(output);
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().ContainAll(
            "yield return this.@First;",
            "yield return this.@Second;",
            "public override string ToString()");
    }

    private static CSharpCompilation CreateCompilation(params string[] sources)
    {
        return CSharpCompilation.Create("ValueObjectGeneratorTest",
            sources.Select((source, index) => CSharpSyntaxTree.ParseText(source, ParseOptions, $"Source{index}.cs")),
            References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
    }

    private static CSharpGeneratorDriver CreateDriver()
    {
        return CSharpGeneratorDriver.Create([new ValueObjectGenerator().AsSourceGenerator()],
            parseOptions: ParseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
    }

    private static (GeneratorDriverRunResult Result, Compilation Output) Generate(CSharpCompilation compilation)
    {
        var driver = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out _,
            TestContext.Current.CancellationToken);
        return (driver.GetRunResult(), output);
    }

    private static void AssertCompiles(Compilation compilation)
    {
        compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Should().BeEmpty();
    }
}
