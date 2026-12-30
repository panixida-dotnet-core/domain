using PANiXiDA.Core.Domain.Analyzers.UnitTests.Configuration;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "State checks ignore explicitly marked test projects and still run in other assemblies")]
    [InlineData(TestProjectOptions.TestProject, "true", true)]
    [InlineData(TestProjectOptions.TestingPlatformApplication, "TrUe", true)]
    [InlineData(TestProjectOptions.TestProject, "false", false)]
    [InlineData(TestProjectOptions.TestingPlatformApplication, "", false)]
    public async Task State_Should_SkipOnlyTestProjects_When_ReadingBuildProperties(string property, string value, bool isTest)
    {
        const string source = """
            public sealed class Model() : AggregateRoot<Id>(default)
            {
                public string Name { get; set; } = string.Empty;
            }
            """;
        var compilation = CreateCompilation(source, "Consumer.Tests");
        var options = TestProjectOptions.Create(property, value);

        var diagnostics = await AnalyzeAsync(compilation, options);

        if (isTest)
        {
            Assert.Empty(diagnostics);
            return;
        }

        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN001");
        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN003");
    }
}
