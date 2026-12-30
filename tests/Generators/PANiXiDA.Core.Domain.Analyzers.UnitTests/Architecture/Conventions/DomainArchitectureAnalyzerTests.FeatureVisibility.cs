using Microsoft.CodeAnalysis.CSharp;

using PANiXiDA.Core.Domain.Analyzers.UnitTests.Configuration;
using PANiXiDA.Core.Domain.SourceGenerators.Enumerations;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string FeatureVisibilityRule = "PDOMAIN031";

    [Theory(DisplayName = "Value objects, policies and specifications must be visible outside the Domain assembly")]
    [InlineData("ValueObjects")]
    [InlineData("Policies")]
    [InlineData("Specifications")]
    [InlineData("Policies.Access")]
    public async Task FeatureVisibility_Should_ReportHiddenClasses_When_NamespaceContainsFeatureSegment(string category)
    {
        var source = $$"""
            namespace Sample.Domain.Users.{{category}};
            internal sealed class Hidden;
            sealed record Implicit;
            file sealed class Local;
            internal readonly struct Owner
            {
                public sealed class Inaccessible;
            }
            public static class Container
            {
                private sealed class Nested<T>;
                public sealed class Visible;
            }
            public sealed record Model;
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source, DomainAssembly));

        var token = TestContext.Current.CancellationToken;
        Assert.Equal(["Hidden", "Implicit", "Inaccessible", "Local", "Nested"],
            diagnostics.Select(item => item.Location.SourceTree!.GetText(token).ToString(item.Location.SourceSpan)).Order());
        Assert.All(diagnostics, diagnostic => Assert.Equal(FeatureVisibilityRule, diagnostic.Id));
    }

    [Theory(DisplayName = "Domain class visibility checks use exact namespace segments and class symbols")]
    [InlineData("Sample.Application", "Users.ValueObjects", "internal sealed class Address;")]
    [InlineData(DomainAssembly, "Users.OtherPolicies", "internal sealed class Rule;")]
    [InlineData(DomainAssembly, "Users.SpecificationsExtra", "internal sealed class Rule;")]
    [InlineData(DomainAssembly, "Users.valueObjects", "internal sealed class Address;")]
    [InlineData(DomainAssembly, "Users.Policies", "internal interface IRule; internal readonly record struct Rule;")]
    [InlineData(DomainAssembly, "Users.Policies", "[System.Runtime.CompilerServices.CompilerGenerated] internal sealed class Detail;")]
    public async Task FeatureVisibility_Should_IgnoreUnrelatedTypes_When_AnalyzingAProject(string assembly, string scope, string declaration)
    {
        var compilation = CreateCompilation($"namespace Sample.Domain.{scope}; {declaration}", assembly);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "An unrelated CompilerGenerated attribute cannot hide a Domain class")]
    public async Task FeatureVisibility_Should_ReportHiddenClass_When_AttributeOnlySharesTheCompilerGeneratedName()
    {
        const string source = """
            namespace Sample
            {
                public sealed class CompilerGeneratedAttribute : System.Attribute;
            }
            namespace Sample.Domain.Users.Policies
            {
                [Sample.CompilerGenerated]
                internal sealed class AccessPolicy;
            }
            """;

        var issue = Assert.Single(await AnalyzeAsync(CreateCompilation(source, DomainAssembly)));

        Assert.Equal(FeatureVisibilityRule, issue.Id);
        Assert.Contains("AccessPolicy", issue.GetMessage());
    }

    [Theory(DisplayName = "Only the generated enumeration cache is exempt from feature visibility checks")]
    [InlineData("", false)]
    [InlineData("private sealed class EnumerationValues;", true)]
    public async Task FeatureVisibility_Should_IgnoreOnlyGeneratedCache_When_EnumerationIsInFeatureNamespace(string member, bool hasHiddenClass)
    {
        var source = Imports + "\n" + $$"""
            namespace Sample.Domain.Policies.Orders.Enumerations;
            public sealed partial class Status : Enumeration<Status>
            {
                public static readonly Status Open = new(1, nameof(Open));
                private Status(int id, string name) : base(id, name) { }
                {{member}}
            }
            """;
        var compilation = RunGenerator(CreateCompilation(source, DomainAssembly), new EnumerationGenerator());

        var diagnostics = await AnalyzeAsync(compilation);

        if (hasHiddenClass)
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal(FeatureVisibilityRule, issue.Id);
            Assert.Equal("Consumer.cs", issue.Location.SourceTree!.FilePath);
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Fact(DisplayName = "Partial value objects report one visibility diagnostic on the authored declaration")]
    public async Task FeatureVisibility_Should_ReportOnceOnAuthorSource_When_ValueObjectHasGeneratedMembers()
    {
        const string scope = "namespace Sample.Domain.Users.ValueObjects;";
        const string generated = scope + " internal sealed partial class Address;";
        const string authored = Imports + "\n" + scope + " internal sealed partial class Address : ValueObject { private Address() { } "
            + ValueObjectEquality + " }";
        var compilation = CreateCompilation(generated, DomainAssembly, "Address.g.cs")
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(authored, path: "Address.cs", cancellationToken: TestContext.Current.CancellationToken));

        var issue = Assert.Single(await AnalyzeAsync(compilation));

        Assert.Equal(FeatureVisibilityRule, issue.Id);
        Assert.Equal("Address.cs", issue.Location.SourceTree!.FilePath);
    }

    [Fact(DisplayName = "Domain class visibility checks skip test projects")]
    public async Task FeatureVisibility_Should_IgnoreTestProjects_When_AssemblyEndsWithDomain()
    {
        const string source = "namespace Sample.Domain.Users.Policies; internal sealed class Rule;";
        var options = TestProjectOptions.Create(TestProjectOptions.TestProject, bool.TrueString);

        var diagnostics = await AnalyzeAsync(CreateCompilation(source, DomainAssembly), options: options);

        Assert.Empty(diagnostics);
    }
}
