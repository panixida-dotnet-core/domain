using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Fact(DisplayName = "One diagnostic uses each source location when two derived entities share an invalid base")]
    public async Task Analyze_Should_ReportOnce_When_SourceBaseIsShared()
    {
        var compilation = CreateCompilation("""
            public abstract class Base
            {
                public Id GetterOnly { get; }
                protected internal Id Writable;
                public ref Id Borrow() => ref Writable;
                internal IReadOnlyCollection<Id> Items => new List<Id>();
            }

            public sealed class First : Base, IEntity;
            public sealed class Second : Base, IEntity;
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(3, diagnostics.Count(diagnostic => diagnostic.Id == "PDOMAIN003"));
        Assert.Single(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN005");
        Assert.All(diagnostics, diagnostic => Assert.Equal("Model.cs", diagnostic.Location.SourceTree?.FilePath));
    }

    [Theory(DisplayName = "A source base collection is checked when an entity inherits its effective getter or method")]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public override IReadOnlyCollection<Id> Items => _items.AsReadOnly();", "", false)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public override IReadOnlyCollection<Id> Items => base.Items;", "", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public override IReadOnlyCollection<Id> Items => _items.AsReadOnly();", "public sealed class Second : Base, IEntity;", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public new IReadOnlyCollection<Id> Items => _items.AsReadOnly();", "", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items { get => _items; set { } }",
        "public override IReadOnlyCollection<Id> Items { set { } }", "", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Get() => _items;",
        "public override IReadOnlyCollection<Id> Get() => _items.AsReadOnly();", "", false)]
    [InlineData("public virtual void Get(out IReadOnlyCollection<Id> items) => items = _items;",
        "public override void Get(out IReadOnlyCollection<Id> items) => items = _items.AsReadOnly();", "", false)]
    public async Task Analyze_Should_CheckEffectiveBaseCollection_When_EntitiesOverrideMembers(
        string baseMember, string derivedMember, string otherEntity, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public abstract class Base
            {
                protected readonly List<Id> _items = [];
                public Id WriteOnly { set { } }
                {{baseMember}}
            }

            public sealed class Model : Base, IEntity
            {
                {{derivedMember}}
            }

            {{otherEntity}}
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports ? 1 : 0, diagnostics.Count(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Fact(DisplayName = "An override of a generic base getter replaces the inherited getter through an intermediate class")]
    public async Task Analyze_Should_SkipOverriddenBaseGetter_When_AncestorsAreGeneric()
    {
        var compilation = CreateCompilation("""
            public abstract class Base<T>
            {
                protected readonly List<T> _items = [];
                public virtual IReadOnlyCollection<T> Items => _items;
            }

            public abstract class Intermediate : Base<Id>
            {
                public override IReadOnlyCollection<Id> Items => _items;
            }

            public sealed class Model : Intermediate, IEntity
            {
                public override IReadOnlyCollection<Id> Items => _items.AsReadOnly();
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN005");
    }

    [Fact(DisplayName = "External getters are exempt when an entity inherits library state")]
    public async Task Analyze_Should_RespectExternalGetterOnlyState_When_BaseComesFromMetadata()
    {
        var external = CreateCompilation("""
            public abstract class External : IWritableReference
            {
                private Id _id;
                public Id GetterOnly { get; }
                public Id Setter { get; set; }
                ref Id IWritableReference.Borrow() => ref _id;
            }
            """, assemblyName: "ExternalDomain");
        using var stream = new MemoryStream();
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.True(external.Emit(stream, cancellationToken: cancellationToken).Success);
        var compilation = CreateCompilation("public sealed class Model() : External, IEntity;")
            .AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage().Contains("External.Setter", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage().Contains("Borrow", StringComparison.Ordinal));
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("PDOMAIN003", diagnostic.Id);
            Assert.Equal("Model.cs", diagnostic.Location.SourceTree?.FilePath);
        });
    }
}
