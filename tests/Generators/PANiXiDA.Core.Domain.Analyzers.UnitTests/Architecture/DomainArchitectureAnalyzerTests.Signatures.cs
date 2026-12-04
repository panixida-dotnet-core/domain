using Microsoft.CodeAnalysis.CSharp;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string DomainTypes = """
        public sealed class Child : Entity<Id>
        {
            private Child(Id id) : base(id) { }
        }

        public sealed class Root : AggregateRoot<Id>
        {
            private Root(Id id) : base(id) { }
        }

        public sealed class Choice() : Enumeration<Choice>(1, "choice");
        """;

    [Theory(DisplayName = "Non-private declared entity methods and factories require domain inputs")]
    [InlineData("public static Model Create(string name) => new(Id.New());", true)]
    [InlineData("internal void Write(int primitive) { }", true)]
    [InlineData("protected void Write(int primitive) { }", true)]
    [InlineData("public void Write(List<string> primitive) { }", true)]
    [InlineData("public void Write(IEnumerable values) { }", true)]
    [InlineData("public void Write(IReadOnlyList<IReadOnlyList<Id>> nested) { }", true)]
    [InlineData("public void Write(ReadOnlyMemory<Id> values) { }", true)]
    [InlineData("public void Write(ref Id id) { }", true)]
    [InlineData("public void Write(Id? id, Child child, Choice[] choices, IEnumerable<Id> ids) { }", false)]
    [InlineData("public void Write<T>(T id) where T : IStronglyTypedId { }", false)]
    [InlineData("private void Write(string primitive) { }", false)]
    [InlineData("public string this[int index] => \"\";", false)]
    public async Task MethodInputs_Should_RequireDomainTypes_When_DeclaredOnEntity(string method, bool reports)
    {
        var source = $$"""
            {{Identifier}}
            {{DomainTypes}}
            public sealed class Model : AggregateRoot<Id>
            {
                private Model(Id id) : base(id) { }
                {{method}}
            }
            """;

        await CheckRuleAsync(source, "PDOMAIN012", reports);
    }

    [Theory(DisplayName = "Repository signatures accept only permitted domain types and wrappers")]
    [InlineData("Task<Root?> Lookup(Id id, CancellationToken token);", false)]
    [InlineData("ValueTask<IAsyncEnumerable<Id?>> AllAsync(CancellationToken token);", false)]
    [InlineData("Root[,] GetAll();", false)]
    [InlineData("void Add(ref Root root);", false)]
    [InlineData("void Add(Id* id);", false)]
    [InlineData("void Add(int* id);", true)]
    [InlineData("IEnumerable<IEnumerable<Id>> GetAll();", false)]
    [InlineData("T GetAll<T>() where T : IAsyncEnumerable<Id>;", false)]
    [InlineData("T GetAll<T>() where T : IAsyncEnumerable<Guid>;", true)]
    [InlineData("Circular GetAll();", false)]
    [InlineData("Stable<string> GetAll();", false)]
    [InlineData("Wrapped<int> GetAll();", false)]
    [InlineData("Expanding<Id> GetAll();", true)]
    [InlineData("T GetAll<T>() where T : class;", true)]
    [InlineData("Task A(); ValueTask B();", false)]
    [InlineData("Task<Root> Filter(ISpecification<Root> filter);", false)]
    [InlineData("IEnumerable<Choice> Filter(CustomSpecification filter);", false)]
    [InlineData("void Add(ISpecification<IAggregateRoot> spec);", false)]
    [InlineData("int Primitive();", true)]
    [InlineData("Task<IAsyncEnumerable<Child>> GetChildren();", true)]
    [InlineData("Root Filter(ISpecification<Guid> filter);", true)]
    [InlineData("ValueTask<Dictionary<Id, Root>> Indexed();", true)]
    [InlineData("string Primitive { get; }", true)]
    [InlineData("static abstract int Factory();", false)]
    [InlineData("private string Helper() => string.Empty;", false)]
    public async Task RepositorySignatures_Should_ValidateNestedContracts_When_RepositoryInterfaceDeclaresMembers(
        string method, bool reports)
    {
        var source = $$"""
            using PANiXiDA.Core.SpecificationPattern.Abstractions;
            {{Identifier}}
            {{DomainTypes}}
            public unsafe interface IRoots : IRepository<Id, Root>
            {
                {{method}}
            }
            public sealed class CustomSpecification : ISpecification<Root>;
            public interface Circular : IEnumerable<Circular>;
            public interface Stable<T> : IEnumerable<Stable<int>>;
            public interface Wrapped<T> : IEnumerable<Wrapped<List<int>>>;
            public interface Expanding<T> : IEnumerable<Expanding<List<T>>>;

            namespace PANiXiDA.Core.SpecificationPattern.Abstractions
            {
                public interface ISpecification<T>;
            }
            """;

        await CheckRuleAsync(source, "PDOMAIN011", reports);
    }

    [Fact(DisplayName = "Unresolved input and return types are left to the compiler")]
    public async Task Signatures_Should_DeferUnknownTypes_When_CodeIsIncomplete()
    {
        var source = $$"""
            {{Identifier}}
            {{DomainTypes}}
            public interface IRoots : IRepository<Id, Root>
            {
                Unknown Get(Unknown input);
            }
            public sealed class Consumer : Entity<Id>
            {
                private Consumer(Id id) : base(id) { }
                public void Set(Unknown input) => NotBound();
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source), checkCompilation: false);

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "Migrated members on a partial entity are excluded")]
    public async Task MethodInputs_Should_SkipExcludedDeclarations_When_EntityIsPartial()
    {
        var active = Imports + "\n" + Identifier + "\npublic sealed partial class Model : Entity<Id> { private Model(Id id) : base(id) { } }";
        var excluded = CSharpSyntaxTree.ParseText("public sealed partial class Model { public void Migrated(int value) { } }",
            path: "Migrations/Legacy.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CreateCompilation(active).AddSyntaxTrees(excluded);

        Assert.Empty(await AnalyzeAsync(compilation));
    }

    [Fact(DisplayName = "Migrated members on a partial repository are excluded")]
    public async Task RepositorySignatures_Should_SkipExcludedDeclarations_When_RepositoryIsPartial()
    {
        var active = Imports + "\n" + Identifier + "\n" + DomainTypes + "\npublic partial interface IRoots : IRepository<Id, Root>;";
        var excluded = CSharpSyntaxTree.ParseText("public partial interface IRoots { public int Migrated(); }",
            path: "Migrations/Legacy.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CreateCompilation(active).AddSyntaxTrees(excluded);

        Assert.Empty(await AnalyzeAsync(compilation));
    }
}
