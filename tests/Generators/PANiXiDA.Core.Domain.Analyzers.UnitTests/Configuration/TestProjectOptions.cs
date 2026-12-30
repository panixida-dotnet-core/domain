using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Configuration;

internal sealed class TestProjectOptions : AnalyzerConfigOptionsProvider
{
    internal const string TestProject = "build_property.IsTestProject";
    internal const string TestingPlatformApplication = "build_property.IsTestingPlatformApplication";

    private TestProjectOptions(string property, string value)
    {
        GlobalOptions = new TestProjectProperties(property, value);
    }

    public override AnalyzerConfigOptions GlobalOptions { get; }

    public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

    public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;

    internal static AnalyzerOptions Create(string property, string value) => new([], new TestProjectOptions(property, value));

    private sealed class TestProjectProperties(string property, string setting) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = setting;
            return key == property;
        }
    }
}
