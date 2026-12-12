namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Generated state follows the same immutability rules as equivalent authored state")]
    [InlineData("sealed partial record", "DomainEvent", "", EventImmutabilityRule, false)]
    [InlineData("sealed partial record", "DomainEvent", "", EventImmutabilityRule, true)]
    [InlineData("sealed partial class", "ValueObject", "private Sample() { } " + ValueObjectEquality, "PDOMAIN007", false)]
    [InlineData("sealed partial class", "ValueObject", "private Sample() { } " + ValueObjectEquality, "PDOMAIN007", true)]
    [InlineData("sealed partial class", "Enumeration<Sample>", "private Sample() : base(1, \"sample\") { }", "PDOMAIN008", false)]
    [InlineData("sealed partial class", "Enumeration<Sample>", "private Sample() : base(1, \"sample\") { }", "PDOMAIN008", true)]
    [InlineData("readonly partial struct", "IStronglyTypedId", "public Guid Value { get; }", "PDOMAIN010", false)]
    [InlineData("readonly partial struct", "IStronglyTypedId", "public Guid Value { get; }", "PDOMAIN010", true)]
    public async Task ImmutableState_Should_MatchAuthoredDiagnostics_When_GenerationContributesState(
        string declaration, string baseType, string members, string rule, bool fullyGenerated)
    {
        var authored = $"public {declaration} Sample : {baseType} {{ {members} }}";
        var compilation = CreateCompilation(fullyGenerated ? "" : Imports + "\n" + authored, DomainAssembly, "Sample.cs");

        const string invalidState = "private readonly List<int> _state;";
        const string validState = "private readonly ImmutableArray<int> _state;";
        var invalid = await AnalyzeAsync(Generate(compilation, Complete(invalidState)));
        var valid = await AnalyzeAsync(Generate(compilation, Complete(validState)));

        var diagnostic = Assert.Single(invalid, item => item.Id == rule);
        Assert.Contains("_state", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.EndsWith(fullyGenerated ? "ConventionOutput.cs" : "Sample.cs", diagnostic.Location.SourceTree!.FilePath, StringComparison.Ordinal);
        Assert.DoesNotContain(valid, item => item.Id == rule);
        Assert.Equal(rule == EventImmutabilityRule, invalid.Any(item => item.Id == EventPayloadRule));
        Assert.Equal(rule == EventImmutabilityRule, valid.Any(item => item.Id == EventPayloadRule));

        string Complete(string field) => Imports + "\n" + (fullyGenerated
            ? $"public {declaration} Sample : {baseType} {{ {members} {field} }}"
            : $"public {declaration} Sample {{ {field} }}");
    }

    [Fact(DisplayName = "Generated attributes keep one diagnostic for immutable state")]
    public async Task ImmutableState_Should_ReportOnce_When_ATypeHasTheGeneratedCodeAttribute()
    {
        const string source = """
            [System.CodeDom.Compiler.GeneratedCode("Test", "1")]
            public sealed record Sample : DomainEvent
            {
                private int _state;
            }
            """;
        var compilation = CreateCompilation(Imports + "\n" + source, DomainAssembly, "Sample.cs");

        var diagnostics = await AnalyzeAsync(compilation);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(EventImmutabilityRule, diagnostic.Id);
        Assert.Contains("_state", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Empty(diagnostic.Properties);
    }
}
