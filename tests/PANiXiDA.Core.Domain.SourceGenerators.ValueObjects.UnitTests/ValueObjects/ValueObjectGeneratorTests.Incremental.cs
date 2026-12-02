using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PANiXiDA.Core.Domain.SourceGenerators.ValueObjects.UnitTests.ValueObjects;

public sealed partial class ValueObjectGeneratorTests
{
    [Fact(DisplayName = "Adding a stored property updates generated equality and component names")]
    public void Generate_AfterPropertyIsAdded_UpdatesBothMethods()
    {
        var compilation = CreateCompilation("""
            public sealed partial class Value : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public int First { get; } = 1;
            }
            """);
        var driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var added = CSharpSyntaxTree.ParseText("""
            public sealed partial class Value
            {
                public string Second { get; } = "second";
            }
            """, ParseOptions, "Source1.cs", cancellationToken: TestContext.Current.CancellationToken);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation.AddSyntaxTrees(added), out var output, out _,
            TestContext.Current.CancellationToken);

        AssertCompiles(output);
        var result = driver.GetRunResult();
        result.Diagnostics.Should().BeEmpty();
        string source = result.Results.Single().GeneratedSources.Single().SourceText.ToString();
        source.Should().ContainAll(
            "yield return this.@First;",
            "yield return this.@Second;",
            "[\"First\", \"Second\"]");
    }

    [Theory(DisplayName = "Adding a manual override removes only its generated implementation")]
    [InlineData("protected override System.Collections.Generic.IEnumerable<object?> GetEqualityComponents() => [Number];", "GetEqualityComponents")]
    [InlineData("public override string ToString() => \"manual\";", "ToString")]
    public void Generate_AfterManualOverrideIsAdded_RemovesConflictingGeneratedMethod(
        string method,
        string methodName)
    {
        var compilation = CreateCompilation("""
            public sealed partial class Value : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public int Number { get; } = 1;
            }
            """);
        var driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var added = CSharpSyntaxTree.ParseText("public sealed partial class Value { " + method + " }", ParseOptions,
            "Manual.cs", cancellationToken: TestContext.Current.CancellationToken);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation.AddSyntaxTrees(added), out var output, out _,
            TestContext.Current.CancellationToken);

        AssertCompiles(output);
        var result = driver.GetRunResult();
        result.Diagnostics.Should().BeEmpty();
        var methodNames = result.Results.Single().GeneratedSources.Single().SyntaxTree
            .GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<MethodDeclarationSyntax>()
            .Select(declaration => declaration.Identifier.ValueText);
        methodNames.Should().NotContain(methodName);
    }

    [Fact(DisplayName = "Generator reuses unchanged output after unrelated source edits")]
    public void Generate_AfterUnrelatedEdit_ReusesGeneratedOutput()
    {
        var compilation = CreateCompilation("""
            public sealed partial class Value : PANiXiDA.Core.Domain.ValueObjects.ValueObject
            {
                public int Number { get; } = 1;
            }
            """);
        var driver = CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var added = CSharpSyntaxTree.ParseText("class Unrelated { }", ParseOptions,
            cancellationToken: TestContext.Current.CancellationToken);

        driver = driver.RunGenerators(compilation.AddSyntaxTrees(added), TestContext.Current.CancellationToken);

        var outputs = driver.GetRunResult().Results.Single().TrackedOutputSteps.Values
            .SelectMany(steps => steps).SelectMany(step => step.Outputs);
        outputs.Should().NotBeEmpty().And.OnlyContain(output => output.Reason == IncrementalStepRunReason.Cached);
    }
}
