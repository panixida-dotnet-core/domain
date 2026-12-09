namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Aggregate locations use the same pluralization as the API")]
    [InlineData("Person", "People")]
    [InlineData("Child", "Children")]
    [InlineData("People", "Peoples")]
    [InlineData("Fish", "Fish")]
    public async Task AggregateLocation_Should_AcceptThePluralFolder_When_TheNamespaceAndFileMatch(string type, string plural)
    {
        var source = $$"""
            namespace Sample.Domain.{{plural}};
            public sealed class {{type}} : IAggregateRoot
            {
                private {{type}}() { }
                public IReadOnlyCollection<DomainEvent> GetDomainEvents() => [];
                public void ClearDomainEvents() { }
            }
            """;
        var compilation = CreateLocationCompilation(source, $"{plural}/{type}.cs");

        Assert.Empty(await AnalyzeNewLocationsAsync(compilation, AggregateLocationRule));
    }

    [Theory(DisplayName = "Changing the aggregate namespace or file produces its own error")]
    [InlineData("Sample.Domain.People", "People/Wrong.cs", false, true)]
    [InlineData("Sample.Domain.Other", "People/Person.cs", true, false)]
    [InlineData("Sample.Domain.Other", "Other/Person.cs", true, true)]
    public async Task AggregateLocation_Should_CheckNamespaceAndFileSeparately_When_AggregateIsMisplaced(
        string typeNamespace, string path, bool wrongNamespace, bool wrongFile)
    {
        var compilation = CreateLocationCompilation(PersonAggregate.Replace("Sample.Domain.People", typeNamespace, StringComparison.Ordinal), path);
        var diagnostics = await AnalyzeNewLocationsAsync(compilation, AggregateLocationRule);

        Assert.Equal(wrongNamespace, diagnostics.Any(diagnostic => diagnostic.GetMessage().Contains("namespace 'Sample.Domain.People'", StringComparison.Ordinal)));
        Assert.Equal(wrongFile, diagnostics.Any(diagnostic => diagnostic.GetMessage().Replace('\\', '/').Contains("People/Person.cs", StringComparison.Ordinal)));
    }
}
