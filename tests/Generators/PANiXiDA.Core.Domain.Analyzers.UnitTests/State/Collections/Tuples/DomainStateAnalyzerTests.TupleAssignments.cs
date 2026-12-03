using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Deconstruction reads payloads selected by an element operator")]
    [InlineData("public void Get(out object item) { (item, _) = new[] { ((object)_items, 0) }.First(); }", true)]
    [InlineData("public void Get(out object item) => (item, _) = new[] { ((object)_items, 0) }.First();", true)]
    [InlineData("public void Get(out object item) => (item, _) = new[] { ((object)_items.AsReadOnly(), 0) }.First();", false)]
    [InlineData("public void Get(out object item) => (item, _) = new[] { ((object)1, 0), ((object)_items, 1) }.Last();", true)]
    [InlineData("public void Get(out object item) => (item, _) = new[] { ((object)1, 0), ((object)_items, 1) }.First();", false)]
    [InlineData("public void Get(out object item) => (_, (item, _)) = new[] { (0, ((object)_items, 1)) }.First();", true)]
    [InlineData("public void Get(out object? item) => (item, _) = Array.Empty<(List<Id>?, int)>().FirstOrDefault();", false)]
    [InlineData("public void Get(out object item) => (item, _) = Create(); private (object, int) Create() => (1, 0);", false)]
    [InlineData("public void Get(out object item) => (item, _) = Create(); private (List<Id>, int) Create() => (_items, 0);", true)]
    [InlineData("public object Get() => new[] { ((object)_items, 0) }.First().Item1;", true)]
    public Task Analyze_Should_ReadSelectedTupleFields_When_CheckingCollectionProtection(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Only reaching updates are expanded in a chain of tuple assignments")]
    [InlineData("1", false, false)]
    [InlineData("_items", false, true)]
    [InlineData("1", true, false)]
    [InlineData("_items", true, true)]
    public async Task Analyze_Should_OnlyExpandReachingUpdates_When_TupleAssignmentsReadEarlierValues(string initialValue, bool conditional, bool reports)
    {
        const string assignment = "pair = keep ? pair : (0, (object)1);";
        var updates = string.Join(Environment.NewLine, Enumerable.Repeat(conditional ? $"if (apply) {assignment}" : assignment, 24));
        var source = $$"""
            public sealed class Model : IEntity
            {
                private readonly List<Id> _items = [];

                public ImmutableArray<(int, object)> Get(bool keep, bool apply) => new[] { 0 }.Select(_ =>
                {
                    var pair = (0, (object){{initialValue}});
                    {{updates}}
                    return pair;
                }).ToImmutableArray();
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Theory(DisplayName = "Deconstruction checks the value reaching each exposed collection")]
    [InlineData("(Items, _) = (_items, 0);", true)]
    [InlineData("(Items, _) = (_items.AsReadOnly(), 0);", false)]
    [InlineData("(_, Items) = (_items, _items.AsReadOnly());", false)]
    [InlineData("(_, (Items, _)) = (0, (_items, 0));", true)]
    [InlineData("var values = (_items, 0); (Items, _) = values;", true)]
    [InlineData("var values = (_items.AsReadOnly(), 0); (Items, _) = values;", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); (Items, _) = values;", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items, 0); (Items, _) = values;", true)]
    [InlineData("var original = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); var copy = original; (Items, _) = copy;", false)]
    [InlineData("var values = (0, ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 1)); (_, (Items, _)) = values;", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); values.Item2 = 1; (Items, _) = values;", false)]
    [InlineData("var values = (new Source(_items, 0), 0); values.Item2 = 1; ((Items, _), _) = values;", true)]
    [InlineData("Run(); void Run() { var values = ((IReadOnlyCollection<Id>)_items, 0); values.Item2 = 1; (Items, _) = values; }", true)]
    [InlineData("_ = new[] { 0 }.Select(value => { var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); values.Item2 = 1; (Items, _) = values; return 0; }).ToArray();", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); values.Item1 = _items; (Items, _) = values;", true)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); ref var alias = ref values; alias.Item1 = _items; (Items, _) = values;", true)]
    [InlineData("(IReadOnlyCollection<Id>, int) values; values = (_items, 0); (Items, _) = values;", true)]
    [InlineData("(Items, _) = _items.Count == 0 ? ((IReadOnlyCollection<Id>)_items, 0) : (_items.AsReadOnly(), 0);", true)]
    [InlineData("(Items, _) = _items.Count switch { 0 => ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0), _ => (_items, 0) };", true)]
    [InlineData("(Items, _) = new Source(_items, 0);", true)]
    [InlineData("(Items, _) = (null!, 0);", false)]
    public async Task Analyze_Should_CheckAssignedCollection_When_StorageIsUpdatedByDeconstruction(string assignment, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed record Source(List<Id> Items, int Count);
            public sealed class Model : IEntity
            {
                private readonly List<Id> _items = [];
                public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>());
                public void Change()
                {
                    {{assignment}}
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Theory(DisplayName = "Deconstruction recognizes standard conversions to read-only memory")]
    [InlineData("new Memory<Id>(new Id[1])", false)]
    [InlineData("new Id[1]", false)]
    [InlineData("new CustomView()", true)]
    public async Task Analyze_Should_RespectCollectionConversions_When_StorageIsUpdatedByDeconstruction(
        string value, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                public ReadOnlyMemory<Id> Items { get; private set; }
                public void Change()
                {
                    (Items, _) = ({{value}}, 0);
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Theory(DisplayName = "Tuple and Deconstruct outputs use the conversion to the target member type")]
    [InlineData("ReadOnlyMemory<Id>", "var values = (new Memory<Id>(new Id[1]), 0); (Items, _) = values;", false)]
    [InlineData("ReadOnlyMemory<Id>", "var values = (new Id[1], 0); (Items, _) = values;", false)]
    [InlineData("ReadOnlyMemory<Id>", "(Items, _) = new MemoryResult(new Memory<Id>(new Id[1]), 0);", false)]
    [InlineData("ReadOnlyMemory<Id>", "var values = (new CustomView(), 0); (Items, _) = values;", true)]
    [InlineData("CustomResult", "var values = (new List<Id>(), 0); (Items, _) = values;", true)]
    [InlineData("CustomResult", "var values = (default(Id), 0); (Items, _) = values;", false)]
    [InlineData("CustomResult", "(Items, _) = new ProjectedResult<List<Id>>(new List<Id>(), 0);", true)]
    [InlineData("CustomResult", "(Items, _) = new ProjectedResult<Id>(default, 0);", false)]
    [InlineData("ReadOnlyMemory<Id>", "(Items, _) = new ProjectedResult<CustomView>(new CustomView(), 0);", true)]
    public async Task Analyze_Should_RespectElementConversion_When_AnAlreadyTypedValueIsDeconstructed(
        string targetType, string assignment, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed record MemoryResult(Memory<Id> Items, int Count);
            public sealed record ProjectedResult<T>(T Items, int Count);
            public sealed class Model : IEntity
            {
                public {{targetType}} Items { get; private set; }
                public void Change()
                {
                    {{assignment}}
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }
}
