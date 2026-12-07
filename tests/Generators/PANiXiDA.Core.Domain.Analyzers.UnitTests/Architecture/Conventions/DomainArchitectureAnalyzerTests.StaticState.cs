using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string StaticStateRule = "PDOMAIN020";

    [Theory(DisplayName = "Authored static state must remain recursively immutable")]
    [InlineData("public static int Value = 1;", false)]
    [InlineData("private static int Value = 1;", false)]
    [InlineData("internal static int Value = 1;", false)]
    [InlineData("public static readonly List<int> Values = [1];", false)]
    [InlineData("public static List<int> Values = [1];", false)]
    [InlineData("public static readonly ReadOnlyCollection<int> Values = new List<int>().AsReadOnly();", false)]
    [InlineData("public static readonly MutableElement Value = new();", false)]
    [InlineData("public static readonly ImmutableArray<MutableElement> Values = [];", false)]
    [InlineData("public static int Value { get; private set; }", false)]
    [InlineData("public static List<int> Values { get; } = [];", false)]
    [InlineData("public static event Action? Changed;", false)]
    [InlineData("public static event Action Changed { add { } remove { } }", false)]
    [InlineData("public static int Value { get => 1; set { } }", false)]
    [InlineData("public static ref int Value => ref (new int[1])[0];", false)]
    [InlineData("public static ref int Get() => ref (new int[1])[0];", false)]
    [InlineData("private static class Cache { internal static readonly List<int> Values = []; }", false)]
    [InlineData("public const int Value = 1;", true)]
    [InlineData("public static readonly int Value = 1;", true)]
    [InlineData("public static readonly ImmutableElement Value = new(1);", true)]
    [InlineData("public static readonly ImmutableArray<ImmutableElement> Values = [];", true)]
    [InlineData("public static int Value { get; } = 1;", true)]
    [InlineData("public static ImmutableArray<int> Values { get; } = [];", true)]
    [InlineData("public static int Value => 1;", true)]
    [InlineData("public static ref readonly int Value => ref (new int[1])[0];", true)]
    [InlineData("public static ref readonly int Get() => ref (new int[1])[0];", true)]
    [InlineData("public static MutableElement Create() => new();", true)]
    [InlineData("private static class Defaults { internal const int Value = 1; }", true)]
    public async Task StaticState_Should_CheckAuthoredMembers_When_TheirShapesVary(string members, bool allowed)
    {
        var source = Imports + "\n" + $$"""
            public sealed class Sample { {{members}} }
            public sealed record ImmutableElement(int Value);
            public sealed class MutableElement { public int Value { get; set; } }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source, DomainAssembly));

        Assert.Equal(allowed, diagnostics.All(diagnostic => diagnostic.Id != StaticStateRule));
    }

    [Fact(DisplayName = "Static state checks generated partial members and private metadata state")]
    public async Task StaticState_Should_CheckAllDeclarations_When_PartialAndMetadataMembersExist()
    {
        const string metadata = """
            public abstract class Base<T> { private readonly T _hidden = default!; }
            public sealed class Payload : Base<int[]> { }
            """;
        const string source = """
            public static partial class Model { private static readonly Payload Value = new(); }
            """;
        const string generated = """
            public static partial class Model { private static int Cache; }
            """;
        var token = TestContext.Current.CancellationToken;
        var compilation = CreateCompilation(source, DomainAssembly, references: References.Add(EmitReference(metadata)))
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(generated, path: "Model.Generated.cs", cancellationToken: token),
                CSharpSyntaxTree.ParseText("public static partial class Model { private static int Index; }", path: "Generated/Cache.cs",
                    cancellationToken: token));

        var diagnostics = await AnalyzeAsync(compilation);

        var stateIssues = diagnostics.Where(diagnostic => diagnostic.Id == StaticStateRule).ToArray();
        Assert.Equal(3, stateIssues.Length);
        var issue = Assert.Single(stateIssues, diagnostic => diagnostic.Location.SourceTree!.FilePath == "Consumer.cs");
        Assert.Contains("Model.Value", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("_hidden", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Contains(stateIssues, diagnostic => diagnostic.Location.SourceTree!.FilePath == "Model.Generated.cs"
            && diagnostic.GetMessage().Contains("Cache", StringComparison.Ordinal));
        Assert.Contains(stateIssues, diagnostic => diagnostic.Location.SourceTree!.FilePath == "Generated/Cache.cs"
            && diagnostic.GetMessage().Contains("Index", StringComparison.Ordinal));
    }
}
