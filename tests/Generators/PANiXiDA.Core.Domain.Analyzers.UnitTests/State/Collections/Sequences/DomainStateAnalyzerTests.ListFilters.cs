namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "List.FindAll copies only the retained element payloads")]
    [InlineData("public object Get() => new List<object> { _items }.FindAll(_ => true).ToImmutableArray();", true)]
    [InlineData("public object Get() => new List<object> { _items }.FindAll(_ => false).ToImmutableArray();", false)]
    [InlineData("public object Get() => new List<object> { _items.AsReadOnly() }.FindAll(_ => true).ToImmutableArray();", false)]
    [InlineData("public object Get(Predicate<object> retain) => new List<object> { _items }.FindAll(retain).ToImmutableArray();", true)]
    [InlineData("public object Get(List<object> source, Predicate<object> retain) => source.FindAll(retain).ToImmutableArray();", false)]
    [InlineData("public object Get() => new Custom().FindAll().ToImmutableArray(); private sealed class Custom { public List<object> FindAll() => []; }", false)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.FindAll(_ => true).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new List<object> { _items }.FindAll(_ => true).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public object Get() => new List<object> { _items }.FindAll(_ => true).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public object Get() => Freeze(new List<object> { _items }.FindAll(_ => true)); private static ImmutableArray<object> Freeze(IEnumerable<object> values) => [.. values];", true)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.FindAll(_ => true)[1];", false)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.FindAll(_ => true)[0];", true)]
    public Task Analyze_Should_FollowListFilters(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "List.GetRange retains only elements within its shallow copied range")]
    [InlineData("public object Get() => new List<object> { _items }.GetRange(0, 1).ToImmutableArray();", true)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.GetRange(count: 1, index: 1).ToImmutableArray();", false)]
    [InlineData("public object Get(int index) => new List<object> { _items }.GetRange(index, 0).ToImmutableArray();", false)]
    [InlineData("public object Get(int index) => new List<object> { _items, 1 }.GetRange(index, 1).ToImmutableArray();", true)]
    [InlineData("public object Get(List<object> source) => source.GetRange(0, 1).ToImmutableArray();", false)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.GetRange(0, 2).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.GetRange(0, 2).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.GetRange(0, 2)[1];", false)]
    [InlineData("public object Get() => new List<object> { 1, _items }.GetRange(1, 1)[0];", true)]
    [InlineData("public object Get(int index) => new List<object> { 1, _items }.GetRange(index, 1)[0];", true)]
    [InlineData("public object Get() => new List<object> { 1, _items }.GetRange(1, 1).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public object Get() => Freeze(new List<object> { _items }.GetRange(0, 1)); private static ImmutableArray<object> Freeze(IEnumerable<object> source) => [.. source];", true)]
    public Task Analyze_Should_FollowListRanges(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
