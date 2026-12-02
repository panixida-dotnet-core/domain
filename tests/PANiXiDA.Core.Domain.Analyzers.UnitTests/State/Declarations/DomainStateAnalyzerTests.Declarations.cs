using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "State diagnostics describe forbidden fields when aggregate and entity storage types vary")]
    [InlineData("IAggregateRoot", "private Id? _id;", "")]
    [InlineData("IAggregateRoot", "private Name _name = new();", "")]
    [InlineData("IAggregateRoot", "private Choice _choice = new();", "")]
    [InlineData("IAggregateRoot", "private Child _child = new();", "")]
    [InlineData("IAggregateRoot", "private List<Child> _children = [];", "")]
    [InlineData("IAggregateRoot", "private Dictionary<Id, Child> _children = [];", "")]
    [InlineData("IAggregateRoot", "private List<List<Id>> _children = [];", "")]
    [InlineData("IAggregateRoot", "private Dictionary<Id, Queue<Dictionary<Id, Id>>> _items = [];", "")]
    [InlineData("IAggregateRoot", "private IReadOnlyList<Child[]> _children = [];", "")]
    [InlineData("IAggregateRoot", "private Id[,] _ids = new Id[0, 0];", "")]
    [InlineData("IAggregateRoot", "public string Name { get; private set; } = string.Empty;", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private IEnumerable _items = Array.Empty<Id>();", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private List<List<int>> _values = [];", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private OtherRoot _other = new();", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private OtherRoot[] _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private List<OtherRoot[,]> _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private Task<OtherRoot> _other = Task.FromResult(new OtherRoot());", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private Dictionary<Id, IAggregateRoot> _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private RootList _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private RecursiveList _others = [];", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private ExpandingList<Id> _others = [];", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private Memory<Id> _items;", "")]
    [InlineData("IEntity", "private Name[] _names = [];", "")]
    [InlineData("IEntity", "private Choice _choice = new();", "")]
    [InlineData("IEntity", "private Child _child = new();", "PDOMAIN002")]
    [InlineData("IEntity", "private HashSet<Child> _children = [];", "PDOMAIN002")]
    [InlineData("IEntity", "private OtherRoot _other = new();", "PDOMAIN002")]
    [InlineData("IEntity", "private int _count;", "PDOMAIN002")]
    [InlineData("IEntity", "private ExpandingList<Id> _items = [];", "PDOMAIN002")]
    [InlineData("IEntity", "private dynamic _value;", "PDOMAIN002")]
    public async Task Analyze_Should_CheckStateTypes_When_FieldIsDeclared(string contract, string member, string expected)
    {
        var declaration = contract == "IAggregateRoot" ? "Model() : AggregateRoot<Id>(default)" : "Model : IEntity";
        var source = $$"""
            public sealed class {{declaration}}
            {
                {{member}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory(DisplayName = "Writable state diagnostics identify externally writable members when accessor shapes vary")]
    [InlineData("public Id Value { get; set; }", true)]
    [InlineData("public Id Value { get; internal set; }", true)]
    [InlineData("public Id Value { get; protected internal set; }", true)]
    [InlineData("public Id Value { get; protected set; }", true)]
    [InlineData("public Id Value { get; init; }", true)]
    [InlineData("public Id Value { get; private init; }", true)]
    [InlineData("internal Id Value { get; private set; }", true)]
    [InlineData("public Id Value { get; }", true)]
    [InlineData("private Id Value { get; }", true)]
    [InlineData("public Id Value { get; private set; }", false)]
    [InlineData("public Id Value { set { } }", true)]
    [InlineData("public Id Value { get => _id; private set => _id = value; }", false)]
    [InlineData("protected Id Value => _id;", false)]
    [InlineData("public Id Value { get { return _id; } }", false)]
    [InlineData("public Id Value;", true)]
    [InlineData("internal Id Value;", true)]
    [InlineData("protected internal Id Value;", true)]
    [InlineData("public readonly Id Value;", false)]
    [InlineData("public ref Id Value => ref _id;", true)]
    [InlineData("internal ref Id Borrow() => ref _id;", true)]
    [InlineData("public ref readonly Id Value => ref _id;", false)]
    [InlineData("public ref readonly Id Borrow() => ref _id;", false)]
    [InlineData("Id IWritableValue.Settable { get => _id; set => _id = value; }", true, ", IWritableValue")]
    [InlineData("ref Id IWritableReference.Borrow() => ref _id;", true, ", IWritableReference")]
    public async Task Analyze_Should_ProtectWritableState_When_MemberIsExposed(string member, bool reports, string contract = "")
    {
        var source = $$"""
            public sealed class Model : IEntity{{contract}}
            {
                private Id _id;
                {{member}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(reports ? ["PDOMAIN003"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Fact(DisplayName = "Captured primary constructor parameters are checked when the compiler stores their values")]
    public async Task Analyze_Should_CheckCapturedState_When_EntityUsesPrimaryConstructor()
    {
        var compilation = CreateCompilation("""
            public sealed class Model(int value) : IEntity
            {
                public int Value => value;
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal("PDOMAIN002", Assert.Single(diagnostics).Id);
    }

    [Fact(DisplayName = "Unsupported members are skipped when a model uses events, constants and write-only properties")]
    public async Task Analyze_Should_CheckWritableState_When_OtherMembersArePresent()
    {
        var compilation = CreateCompilation("""
            public sealed class Model : IEntity
            {
                public const int Capacity = 10;
                public event Action? Changed;
                public Id WriteOnly { set => Changed?.Invoke(); }
                public void Change() => WriteOnly = default;
                private sealed class Nested;
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal("PDOMAIN003", Assert.Single(diagnostics).Id);
    }

    [Fact(DisplayName = "Unrelated classes are ignored when they use mutable collections and writable properties")]
    public async Task Analyze_Should_IgnoreUnrelatedClasses_When_SourceUsesSimilarShapes()
    {
        var compilation = CreateCompilation("""
            public sealed class Model
            {
                public List<Id> Values { get; set; } = [];
                public int Count;
            }

            public class UnrelatedBase
            {
                public IEnumerable<Id> Items => new List<Id>();
            }

            public struct UnrelatedStruct
            {
                public IEnumerable<Id> Items => new List<Id>();
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Theory(DisplayName = "State types include domain and collection constraints when a model declares generic storage")]
    [InlineData("AbstractValue")]
    [InlineData("IEnumerable<Id>")]
    public async Task Analyze_Should_AcceptGenericState_When_TheFieldHasADomainConstraint(string constraint)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model<T> : IEntity where T : {{constraint}}
            {
                private T? _value;
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "The analyzer ignores projects without a reference to the domain contract")]
    public async Task Analyze_Should_SkipCompilation_When_EntityContractIsMissing()
    {
        var compilation = CreateWithoutDomainLibrary("public sealed class Model;");

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "Entity diagnostics still run when only the entity contract resolves")]
    public async Task Analyze_Should_HandleMissingOptionalSymbols_When_EntityContractResolves()
    {
        var compilation = CreateWithoutDomainLibrary("""
            namespace PANiXiDA.Core.Domain.Entities
            {
                public interface IEntity;
                public sealed class Model : IEntity
                {
                    private int _value;
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal("PDOMAIN002", Assert.Single(diagnostics).Id);
    }
}
