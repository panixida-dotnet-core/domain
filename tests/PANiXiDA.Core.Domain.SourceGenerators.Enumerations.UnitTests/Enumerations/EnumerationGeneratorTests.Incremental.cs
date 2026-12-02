using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace PANiXiDA.Core.Domain.SourceGenerators.Enumerations.UnitTests.Enumerations;

public sealed partial class EnumerationGeneratorTests
{
    [Fact(DisplayName = "Generator preserves unchanged output when unrelated source changes")]
    public void Generate_AfterUnrelatedEdit_ReusesGeneratedOutput()
    {
        var compilation = CreateCompilation("""
            public partial class Status(int id, string name) : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>(id, name)
            {
                public static readonly Status Item = new(1, "Item");
            }
            """);
        GeneratorDriver driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var updated = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated { }", ParseOptions,
            cancellationToken: TestContext.Current.CancellationToken));

        driver = driver.RunGenerators(updated, TestContext.Current.CancellationToken);

        var outputs = driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(steps => steps).SelectMany(step => step.Outputs);
        outputs.Should().NotBeEmpty().And.OnlyContain(output => output.Reason == IncrementalStepRunReason.Cached);
    }

    [Fact(DisplayName = "Generator updates field access after a value is added")]
    public void Generate_AfterAddingValue_UpdatesProvider()
    {
        var compilation = CreateCompilation("""
            public partial class Status(int id, string name) : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>(id, name)
            {
                public static readonly Status First = new(1, "First");
            }
            """);
        GeneratorDriver driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var updated = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            public partial class Status
            {
                public static readonly Status Second = new(2, "Second");
            }
            """, ParseOptions, cancellationToken: TestContext.Current.CancellationToken));

        driver = driver.RunGeneratorsAndUpdateCompilation(updated, out var output, out _,
            TestContext.Current.CancellationToken);

        AssertCompiles(output);
        string source = driver.GetRunResult().Results.Single().GeneratedSources.Single().SourceText.ToString();
        source.Should().ContainAll(".@First", ".@Second");
    }

    [Theory(DisplayName = "Generator refreshes values after editing a secondary partial without a base list")]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_AfterEditingSecondaryPartial_UpdatesProvider(bool removeValue)
    {
        const string withoutValue = "public partial class Status { }";
        const string withValue = """
            public partial class Status
            {
                public static readonly Status Second = new(2, "Second");
            }
            """;
        var compilation = CreateCompilation("""
            public partial class Status(int id, string name) : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>(id, name)
            {
                public static readonly Status First = new(1, "First");
            }
            """,
            removeValue ? withValue : withoutValue);
        GeneratorDriver driver = CreateDriver().RunGeneratorsAndUpdateCompilation(
            compilation,
            out var initialOutput,
            out _,
            TestContext.Current.CancellationToken);
        AssertCompiles(initialOutput);
        string initialSource = driver.GetRunResult().Results.Single().GeneratedSources.Single().SourceText.ToString();
        var secondaryTree = compilation.SyntaxTrees.Last();
        var editedTree = secondaryTree.WithChangedText(SourceText.From(removeValue ? withoutValue : withValue));
        var updated = compilation.ReplaceSyntaxTree(secondaryTree, editedTree);

        driver = driver.RunGeneratorsAndUpdateCompilation(
            updated,
            out var output,
            out _,
            TestContext.Current.CancellationToken);

        updated.SyntaxTrees.First().Should().BeSameAs(compilation.SyntaxTrees.First());
        AssertCompiles(output);
        var result = driver.GetRunResult();
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Should().ContainSingle().Subject.SourceText.ToString();
        source.Should().NotBe(initialSource).And.Contain(".@First");
        if (removeValue)
        {
            source.Should().NotContain(".@Second");
        }
        else
        {
            source.Should().Contain(".@Second");
        }

        var (freshResult, _) = Generate(updated);
        source.Should().Be(freshResult.Results.Single().GeneratedSources.Single().SourceText.ToString());
    }

    [Fact(DisplayName = "Generator removes diagnostics after a declaration is made partial")]
    public void Generate_AfterAddingPartial_ReplacesDiagnosticWithProvider()
    {
        const string original = "public class Status(int id, string name) : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>(id, name) { }";
        var compilation = CreateCompilation(original);
        GeneratorDriver driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        driver.GetRunResult().Diagnostics.Should().ContainSingle().Which.Id.Should().Be("PDOMAIN101");
        var corrected = CSharpSyntaxTree.ParseText(original.Replace("public class", "public partial class", StringComparison.Ordinal),
            ParseOptions, "Source0.cs", cancellationToken: TestContext.Current.CancellationToken);
        var updated = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(), corrected);

        driver = driver.RunGeneratorsAndUpdateCompilation(updated, out var output, out _,
            TestContext.Current.CancellationToken);

        AssertCompiles(output);
        driver.GetRunResult().Diagnostics.Should().BeEmpty();
        driver.GetRunResult().Results.Single().GeneratedSources.Should().ContainSingle();
    }
}
