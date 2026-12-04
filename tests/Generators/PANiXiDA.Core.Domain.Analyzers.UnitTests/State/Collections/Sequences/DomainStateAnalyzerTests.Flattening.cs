namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Flattened projections bound expansion before applying a partition")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task Analyze_Should_BoundFlattenedProjectionInputs(bool resultSelector, bool exposesItems)
    {
        string flatten = resultSelector
            ? ".SelectMany(value => new[] { value, value }, (source, item) => item)"
            : ".SelectMany(value => new[] { value, value })";
        string chain = string.Concat(Enumerable.Repeat(flatten, 25));
        string item = exposesItems ? "_items" : "1";

        return CheckReturnedCollectionAsync($$"""
            public ImmutableArray<object> Get() => new object[] { {{item}} }{{chain}}.Take(1).ToImmutableArray();
            """, exposesItems);
    }

    [Fact(DisplayName = "Large projections fall back to analyzing their possible values")]
    public Task Analyze_Should_BoundSelectorProjectionInputs()
    {
        string items = string.Join(", ", Enumerable.Repeat("1", 70));
        return CheckReturnedCollectionAsync($$"""
            public ImmutableArray<object> Get() => new object[] { _items, {{items}} }
                .Select(item => item).Take(1).ToImmutableArray();
            """, reports: true);
    }

    [Theory(DisplayName = "Collection exposure follows values selected by flattened sequences")]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items.AsReadOnly() }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.SelectMany((item, index) => new object[] { index, item }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => true)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool include) => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => include)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { _items.AsReadOnly() }.SelectMany(values => new[] { 0 }.Select(_ => (object)values)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { _items }.SelectMany(values => new[] { 0 }.Select(_ => values)).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => false)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items } }.SelectMany(values => values.Take(1)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items }, new object[] { _items } }.SelectMany(values => values.Skip(1)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items } }.SelectMany(values => values.OfType<object>()).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { 0, _items } }.SelectMany(values => values.OfType<int>()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat(new object[] { _items }, 2).SelectMany(values => values.Where(_ => true)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items } }.SelectMany(values => values).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object[]> input) => input.SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(object[] values) => new[] { 0 }.SelectMany(_ => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<int>().SelectMany(_ => new object[] { _items }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }, (source, item) => source).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { 0 }, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => include ? new[] { 0 } : Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(items => { items ??= []; return items; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(items => { items ??= []; return items; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items } }.SelectMany(items => { items ??= []; return items; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get() => new[] { new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } }.SelectMany(items => { items = new IReadOnlyCollection<Id>[] { _items }; return items; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } }.SelectMany(items => { items = new IReadOnlyCollection<Id>[] { _items }; return items; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } }.SelectMany(items => { items = new IReadOnlyCollection<Id>[] { _items }; return items; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => { include = true; return include ? new[] { 0 } : Array.Empty<int>(); }, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { false }, (source, item) => { item = true; return item ? (object)_items : 0; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false, true }.SelectMany(include => include ? new[] { 0 } : Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool include) => new[] { include }.SelectMany(value => value ? new[] { 0 } : Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => include ? new object[] { _items } : Array.Empty<object>()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => new[] { true }, (source, item) => source ? (object)_items : 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { true }.SelectMany(include => new[] { false }, (source, item) => item ? (object)_items : 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { true }.SelectMany(include => new[] { true }, (source, item) => item ? (object)_items : 0).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.SelectMany(_ => new[] { 0 }, (source, item) => source).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => true), (source, item) => item).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany((source, index) => new object[] { index, _items }, (source, item) => item).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => ImmutableHashSet<int>.Empty, (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableHashSet<int>.Empty.SelectMany(_ => new[] { 0 }, (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }, (source, item) => item).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }, (source, item) => item).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> input) => input.SelectMany(_ => new[] { 0 }, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, IEnumerable<int>> selector) => new[] { 0 }.SelectMany(selector, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, IEnumerable<int>> selector) => new[] { 0 }.SelectMany(selector, (source, item) => (object)item).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => new[] { 0 }, selector).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => Array.Empty<int>(), selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => ImmutableHashSet<int>.Empty, selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> items, Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => items, selector).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => new int[] { }, selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, int> selector) => new[] { 0 }.SelectMany(_ => new[] { 0 }, selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, IEnumerable<int>> collection, Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(collection, selector).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }).OfType<int>().ToImmutableArray();", false)]
    public Task Analyze_Should_CheckCollectionProtection_When_UsingFlattening(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
