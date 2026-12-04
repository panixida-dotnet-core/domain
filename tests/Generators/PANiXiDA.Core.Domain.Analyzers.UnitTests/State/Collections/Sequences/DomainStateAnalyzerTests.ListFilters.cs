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
}
