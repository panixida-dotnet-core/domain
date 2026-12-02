using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Exposed out and ref parameter assignments are checked for collection protection")]
    [InlineData("public void Get(out IReadOnlyCollection<Id> items) => items = _items;", true)]
    [InlineData("public void Get(out IReadOnlyCollection<Id> items) => items = _items.AsReadOnly();", false)]
    [InlineData("internal void Get(ref object items) => items = _items;", true)]
    [InlineData("public void Get(ref IReadOnlyCollection<Id>? items) => items ??= _items;", true)]
    [InlineData("public void Get(out IReadOnlyCollection<Id> items) { var pair = (_items, 0); (items, _) = pair; }", true)]
    [InlineData("public void Get(out object item) { (item, _) = Task.FromResult(((object)_items, 0)).Result; }", true)]
    [InlineData("public void Get(out object item) { (item, _) = Task.FromResult(((object)_items.AsReadOnly(), 0)).Result; }", false)]
    [InlineData("public void Get(out object item) { (_, item) = Task.FromResult(((object)_items, (object)0)).Result; }", false)]
    [InlineData("public void Get(out object item) { var task = Task.FromResult((0, (object)_items)); (_, item) = task.GetAwaiter().GetResult(); }", true)]
    [InlineData("public void Get(out object item) { var pair = Task.FromResult(((object)_items, 0)).Result; pair.Item2 = 1; (item, _) = pair; }", true)]
    [InlineData("public void Get(out object item) { var pair = Task.FromResult(((object)_items, 0)).Result; pair.Item1 = 1; (item, _) = pair; }", false)]
    [InlineData("public void Get(out object items) { var values = ((object)_items, 0); values.Item2 = 1; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var original = ((object)_items, 0); var copy = original; copy.Item2 = 1; (items, _) = copy; }", true)]
    [InlineData("public void Get(out object items) { var original = ((object)1, 0); var copy = original; original.Item1 = _items; copy.Item2 = 1; (items, _) = copy; }", false)]
    [InlineData("public void Get(out object items) { var original = ((object)_items, 0); var copy = original; original.Item1 = 1; copy.Item2 = 1; (items, _) = copy; }", true)]
    [InlineData("public void Get(out object items) { var original = ((object)1, 0); original.Item1 = _items; var copy = original; copy.Item2 = 1; (items, _) = copy; }", true)]
    [InlineData("public void Get(out object items) { var original = ((0, (object)_items), 0); var copy = original; var next = copy; next.Item2 = 1; ((_, items), _) = next; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); values.Item2 = 1; (items, _) = values; }", false)]
    [InlineData("public void Get(out object items) { var values = ((object)_items, 0); values.Item1 = 1; (items, _) = values; }", false)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); values.Item1 = _items; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)_items, 0); values.Item1 = values.Item1; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); values.Item1 = values.Item1; (items, _) = values; }", false)]
    [InlineData("public void Get(bool change, out object items) { var values = ((object)_items, 0); if (change) values.Item1 = 1; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var values = ((0, (object)_items), 0); values.Item2 = 1; ((_, items), _) = values; }", true)]
    [InlineData("public void Get(out int count) { var values = (0, (object)_items); values.Item2 = 1; (count, _) = values; }", false)]
    [InlineData("public void Get(out object items) { var values = (_items, 0); ref var alias = ref values; (items, _) = alias; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); try { values.Item1 = _items; (items, _) = values; } finally { } }", true)]
    [InlineData("void IOutputView.GetExplicit(out IReadOnlyCollection<Id> items) => items = _items;", true)]
    [InlineData("public void Get(ref IReadOnlyCollection<Id> left, ref IReadOnlyCollection<Id> right) => left = ref right;", false)]
    [InlineData("public void Get(IReadOnlyCollection<Id> items) => items = _items;", false)]
    [InlineData("private void Get(out IReadOnlyCollection<Id> items) => items = _items;", false)]
    [InlineData("public void Get() { void Local(out IReadOnlyCollection<Id> items) => items = _items; Local(out _); }", false)]
    public async Task Analyze_Should_CheckAssignedCollection_When_ParameterExposesOutput(string member, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public interface IOutputView
            {
                void GetExplicit(out IReadOnlyCollection<Id> items) => items = Array.Empty<Id>();
            }

            public sealed class Model : IEntity, IOutputView
            {
                private readonly List<Id> _items = [];
                {{member}}
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports ? ["PDOMAIN005"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory(DisplayName = "Awaited tuple deconstruction tracks the assigned public property")]
    [InlineData("_items", true)]
    [InlineData("_items.AsReadOnly()", false)]
    public Task Analyze_Should_TrackAwaitedDeconstructionFields(string value, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>());
            public async Task Update()
            {
                (Items, _) = await Task.FromResult(((IReadOnlyCollection<Id>){{value}}, 0));
            }
            """, reports);
    }

    [Theory(DisplayName = "Collection exposure is validated when stored values are assigned in a constructor")]
    [InlineData("public readonly IReadOnlyCollection<Id> Items;", "Array.AsReadOnly(Array.Empty<Id>())", false)]
    [InlineData("public readonly IReadOnlyCollection<Id> Items;", "new List<Id>()", true)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; }", "Array.AsReadOnly(Array.Empty<Id>())", false)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; }", "new List<Id>()", true)]
    [InlineData("public IReadOnlyCollection<Id>? Items { get; private set; }", "null", false)]
    public async Task Analyze_Should_CheckAssignedCollection_When_StorageIsInitializedInConstructor(
        string declaration, string value, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                {{declaration}}
                public Model() => Items = {{value}};
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports ? ["PDOMAIN005"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }
}
