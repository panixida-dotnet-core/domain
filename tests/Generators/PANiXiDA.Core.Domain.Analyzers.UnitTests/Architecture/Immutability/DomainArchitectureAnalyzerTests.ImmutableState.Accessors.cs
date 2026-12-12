namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Init is immutable but may violate a domain declaration's accessor contract")]
    [InlineData("public sealed record Sample : DomainEvent", "", EventImmutabilityRule, null)]
    [InlineData("public sealed class Sample : ValueObject", ValueObjectEquality, "PDOMAIN007", "PDOMAIN013")]
    [InlineData("public sealed class Sample() : Enumeration<Sample>(1, \"sample\")", "", "PDOMAIN008", "PDOMAIN013")]
    [InlineData("public struct Sample : IStronglyTypedId", "public Guid Value { get; }", "PDOMAIN010", "PDOMAIN015")]
    public async Task ImmutableState_Should_SeparateInitFromSetter_When_DomainPropertyContractsDiffer(
        string declaration, string members, string immutabilityRule, string? propertyRule)
    {
        var init = CreateCompilation(Imports + $"\n{declaration} {{ public int Count {{ get; init; }} {members} }}");
        var setter = CreateCompilation(Imports + $"\n{declaration} {{ public int Count {{ get; private set; }} {members} }}");

        var initDiagnostics = await AnalyzeAsync(init);
        var setterDiagnostics = await AnalyzeAsync(setter);

        Assert.Equal(propertyRule is null ? [] : [propertyRule], initDiagnostics.Select(item => item.Id).Order());
        Assert.Equal(propertyRule is null ? [immutabilityRule] : [immutabilityRule, propertyRule],
            setterDiagnostics.Select(item => item.Id).Order());
    }
}
