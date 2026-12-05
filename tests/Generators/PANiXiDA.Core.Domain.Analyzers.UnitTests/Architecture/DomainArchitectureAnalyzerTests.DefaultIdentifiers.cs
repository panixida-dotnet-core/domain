using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Identifiers;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Default identifier production is determined through Roslyn binding")]
    [InlineData("public Id Get() => default;", true)]
    [InlineData("public object Get() => default(Id);", true)]
    [InlineData("public Id? Get() => default(Id);", true)]
    [InlineData("public Id Get() => new Id();", true)]
    [InlineData("public Id Get() => new Id { };", true)]
    [InlineData("public Id Get() => new();", true)]
    [InlineData("public IdAlias Get() => default;", true)]
    [InlineData("public Id Value = default;", true)]
    [InlineData("public Id Value { get; } = default;", true)]
    [InlineData("public void Set(Id id = default) { }", true)]
    [InlineData("public Id Get(bool choice) => choice ? Id.New() : default;", true)]
    [InlineData("public T Get<T>() where T : struct, IStronglyTypedId => default;", true)]
    [InlineData("public T Get<T>() where T : struct, IStronglyTypedId => new();", true)]
    [InlineData("public T Get<T>() where T : IStronglyTypedId => default;", true)]
    [InlineData("public T Get<T, U>() where T : U where U : IStronglyTypedId => default!;", true)]
    [InlineData("public Id[,] Get() => new Id[1, 2];", true)]
    [InlineData("public Id[] Get(int size) => new Id[size];", true)]
    [InlineData("public Id[] Get() => [default];", true)]
    [InlineData("public Id Get(Id? value) => value.GetValueOrDefault();", true)]
    [InlineData("public Id Get(Id[] ids) => ids.FirstOrDefault();", true)]
    [InlineData("public Id Get(Id[] ids) => Enumerable.SingleOrDefault(ids, id => true);", true)]
    [InlineData("public Id Get(Id[] ids) => ids.LastOrDefault();", true)]
    [InlineData("public Id Get(IQueryable<Id> ids) => ids.FirstOrDefault();", true)]
    [InlineData("public Id Get(Id[] ids) => ids.ElementAtOrDefault(0);", true)]
    [InlineData("public IEnumerable<Id> Get(Id[] ids) => ids.DefaultIfEmpty();", true)]
    [InlineData("public Id Get() => Activator.CreateInstance<Id>();", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id));", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), nonPublic: true);", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: (object[]?)null);", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: []);", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: new object[0]);", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: Array.Empty<string>());", true)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: new object[] { Guid.NewGuid() });", false)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: [Guid.NewGuid()]);", false)]
    [InlineData("public object? Get(int size) => Activator.CreateInstance(typeof(Id), args: new object[size]);", false)]
    [InlineData("public object? Get(object[] args) => Activator.CreateInstance(typeof(Id), args);", false)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: Args()); private object[] Args() => [];", false)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), args: Empty()); private object[] Empty() => [];", false)]
    [InlineData("public object? Get(Guid value) => Activator.CreateInstance(typeof(Id), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, new object[] { value }, null);", false)]
    [InlineData("public object? Get() => Activator.CreateInstance(typeof(Id), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, null, null);", true)]
    [InlineData("public Id Get() => Id.New();", false)]
    [InlineData("public Id? Get() => default;", false)]
    [InlineData("public Id? Get() => default(Id?);", false)]
    [InlineData("public Id? Get() => null;", false)]
    [InlineData("public CancellationToken Get() => default;", false)]
    [InlineData("public int Get() => default;", false)]
    [InlineData("public T Get<T>() where T : struct => default;", false)]
    [InlineData("public T Get<T, A, B, C>() where T : A, B where A : C where B : C => default!;", false)]
    [InlineData("public Id[,] Get() => new Id[1, 0];", false)]
    [InlineData("public Id[] Get() => new Id[1] { Id.New() };", false)]
    [InlineData("public Id[] Get() => [Id.New()];", false)]
    [InlineData("public Id[][] Get() => new Id[1][];", false)]
    [InlineData("public Id[] Get() => Array.Empty<Id>();", false)]
    [InlineData("public Id Get(Id? id) => id.GetValueOrDefault(Id.New());", false)]
    [InlineData("public Id Get(Id[] ids) => ids.FirstOrDefault(Id.New());", false)]
    [InlineData("public Id? Get(Id?[] ids) => ids.FirstOrDefault();", false)]
    [InlineData("public IEnumerable<Id> Get(Id[] ids) => ids.DefaultIfEmpty(Id.New());", false)]
    [InlineData("public int Get() => Activator.CreateInstance<int>();", false)]
    [InlineData("public object? Get(Type type) => Activator.CreateInstance(type);", false)]
    [InlineData("public object? Get() => new object();", false)]
    [InlineData("public IEnumerable<Id> Get(Id[] ids) => ids.Reverse();", false)]
    [InlineData("public Version Get() => new Version(1, 0);", false)]
    [InlineData("public Id Get() => CreateInstance<Id>(); private T CreateInstance<T>() => throw new Exception();", false)]
    public async Task DefaultIdentifiers_Should_ReportOnlyInvalidCases_When_UsedInApplication(string member, bool reports)
    {
        await CheckRuleAsync($"using IdAlias = Id;\n{Identifier}\nnamespace Application {{ public class Consumer {{ {member} }} }}",
            "PDOMAIN016", reports);
    }

    [Theory(DisplayName = "Generated documents and migrations do not report production default identifiers")]
    [InlineData("src/Generated/Auto.cs")]
    [InlineData("src\\Migrations\\Legacy.cs")]
    [InlineData("Auto.g.cs")]
    public async Task DefaultIdentifiers_Should_IgnoreExcludedTrees_When_DefaultExists(string path)
    {
        var source = Imports + "\n" + Identifier + "\npublic class Consumer { public Id Get() => default; }";

        var diagnostics = await AnalyzeAsync(CreateCompilation(source, path: path));

        Assert.Empty(diagnostics);
    }

    [Theory(DisplayName = "Test projects and projects without the Domain contract are ignored")]
    [InlineData("build_property.IsTestProject")]
    [InlineData("build_property.IsTestingPlatformApplication")]
    public async Task Analyzer_Should_IgnoreTestProjectsAndUnrelatedProjects_When_Configured(string testProperty)
    {
        var source = Imports + "\n" + Identifier + "\npublic class Consumer { public Id Get() => default; }";
        var options = new AnalyzerOptions([], new TestProjectOptions(testProperty));
        var unrelated = CreateCompilation("public class Consumer { public int Get() => 0; }",
            references: References.Where(reference => reference.Display != typeof(IStronglyTypedId).Assembly.Location));

        Assert.Empty(await AnalyzeAsync(CreateCompilation(source), options: options));
        Assert.Empty(await AnalyzeAsync(unrelated));
    }

    [Fact(DisplayName = "A partial Domain contract still enables semantic ID checking")]
    public async Task Analyzer_Should_AllowUnavailableDomainTypes_When_OnlyIdentifierContractIsReferenced()
    {
        const string source = """
            using PANiXiDA.Core.Domain.Identifiers;
            public interface IUnrelated;
            public struct Id : IStronglyTypedId;
            public sealed class Consumer { public Id Get() => default; }

            namespace PANiXiDA.Core.Domain.Identifiers
            {
                public interface IStronglyTypedId;
            }
            """;
        var references = References.Where(reference => reference.Display != typeof(IStronglyTypedId).Assembly.Location);
        var diagnostics = await AnalyzeAsync(CreateCompilation(source, references: references));

        Assert.Equal("PDOMAIN016", Assert.Single(diagnostics).Id);
    }

    private sealed class TestProjectOptions(string testProperty, bool globalOnly = false) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new TestProjectProperties(testProperty);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            globalOnly ? new TestProjectProperties(string.Empty) : GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class TestProjectProperties(string testProperty) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = bool.TrueString;
            return key == testProperty;
        }
    }
}
