using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace PANiXiDA.Core.Domain.SourceGenerators.Identifiers.UnitTests.Identifiers;

public sealed partial class StronglyTypedIdGeneratorTests
{
    [Fact(DisplayName = "Adding a manual identifier override removes generated text without restarting the driver")]
    public void Generate_AfterManualOverrideIsAdded_RemovesGeneratedMethod()
    {
        var compilation = CreateCompilation("""
            public partial record struct Id(System.Guid Value) : PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId;
            """, "public partial record struct Id { }");
        GeneratorDriver driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        driver.GetRunResult().Results.Single().GeneratedSources.Should().ContainSingle();
        var secondaryTree = compilation.SyntaxTrees.Last();
        var editedTree = secondaryTree.WithChangedText(SourceText.From("""
            public partial record struct Id
            {
                public override string ToString() => Value.ToString("N");
            }
            """));

        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation.ReplaceSyntaxTree(secondaryTree, editedTree),
            out var output,
            out _,
            TestContext.Current.CancellationToken);

        AssertCompiles(output);
        driver.GetRunResult().Diagnostics.Should().BeEmpty();
        driver.GetRunResult().Results.Single().GeneratedSources.Should().BeEmpty();
    }

    [Fact(DisplayName = "Identifier generation reuses output after unrelated source edits")]
    public void Generate_AfterUnrelatedEdit_ReusesGeneratedOutput()
    {
        var compilation = CreateCompilation("""
            public readonly partial record struct Id(System.Guid Value) : PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId;
            """);
        GeneratorDriver driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var updated = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "class Unrelated { }",
            ParseOptions,
            cancellationToken: TestContext.Current.CancellationToken));

        driver = driver.RunGenerators(updated, TestContext.Current.CancellationToken);

        var outputs = driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(steps => steps).SelectMany(step => step.Outputs);
        outputs.Should().NotBeEmpty().And.OnlyContain(output => output.Reason == IncrementalStepRunReason.Cached);
    }
}
