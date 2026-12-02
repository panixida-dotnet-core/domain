namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Tuple ref aliases use the binding that reaches each read or write")]
    [InlineData("public void Get(out object item) { var pair = ((object)_items, 0); var other = ((object)1, 0); ref var alias = ref pair; (item, _) = alias; alias = ref other; }", true)]
    [InlineData("public void Get(out object item) { var pair = ((object)_items, 0); var other = ((object)1, 0); ref var alias = ref pair; alias = ref other; (item, _) = alias; }", false)]
    [InlineData("public void Get(out object item) { var pair = ((object)1, 0); var other = ((object)_items, 0); ref var alias = ref pair; alias = ref other; (item, _) = alias; }", true)]
    [InlineData("public void Get(out object item) { var pair = ((object)_items, 0); var other = ((object)1, 0); ref var alias = ref pair; ref var saved = ref alias; alias = ref other; (item, _) = saved; }", true)]
    [InlineData("public void Get(bool change, out object item) { var pair = ((object)1, 0); var other = ((object)_items, 0); ref var alias = ref pair; if (change) alias = ref other; (item, _) = alias; }", true)]
    [InlineData("public void Get(out object item) { var pair = ((object)1, 0); var other = ((object)_items, 0); ref var alias = ref pair; alias = ref other; alias = ref pair; (item, _) = alias; }", false)]
    [InlineData("public object Get() { var pair = ((object)1, 0); object external = 0; ref var alias = ref external; alias = ref pair.Item1; alias = _items; return pair; }", true)]
    [InlineData("public object Get() { var pair = ((object)_items, 0); object external = 0; ref var alias = ref external; alias = ref pair.Item1; alias = 1; return pair; }", false)]
    [InlineData("public object Get(bool change) { var pair = ((object)_items, 0); object external = 0; ref var alias = ref pair.Item1; if (change) alias = ref external; alias = 1; return pair; }", true)]
    [InlineData("public object Get(bool change) { var pair = ((object)1, 0); object external = 0; ref var alias = ref external; if (change) alias = ref pair.Item1; alias = _items; return pair; }", true)]
    [InlineData("public ImmutableArray<(object, int)> Get() => new[] { 0 }.Select(_ => { var pair = ((object)1, 0); object external = 0; ref var alias = ref external; alias = ref pair.Item1; alias = _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public void Get(bool change, out object item) { var pair = ((object)1, 0); var other = ((object)_items, 0); ref var alias = ref (change ? ref other : ref pair); (item, _) = alias; }", true)]
    [InlineData("public void Get(bool change, (List<Id>?, int) external, out object? item) { (List<Id>?, int) pair = default; ref var alias = ref (change ? ref pair : ref external); (item, _) = alias; }", true)]
    [InlineData("public void Get(bool change, out object item) { var pair = ((object)1, 0); var other = ((object)_items, 0); ref var alias = ref (change ? ref other : ref pair); alias = ref pair; (item, _) = alias; }", false)]
    [InlineData("public void Get(out object item) { var pair = ((object)1, 0); var other = ((object)_items, 0); ref var alias = ref pair; if (false) alias = ref other; (item, _) = alias; }", false)]
    [InlineData("public void Get(out object item) { var pair = ((object)_items, 0); var other = ((object)1, 0); ref var alias = ref pair; alias = ref other; item = 1; if (false) (item, _) = alias; }", false)]
    [InlineData("public void Get(int count, out object item) { var pair = ((object)_items, 0); ref var alias = ref pair; while (count-- > 0) alias = ref alias; (item, _) = alias; }", true)]
    [InlineData("public void Get(out object item) { var pair = ((object)_items, 0); var other = ((object)1, 0); ref var alias = ref pair; try { (item, _) = alias; } finally { alias = ref other; } }", true)]
    [InlineData("public object Get(bool change) { var pair = ((object)_items, 0); object other = 0; ref var alias = ref (change ? ref pair.Item1 : ref other); try { alias = 1; return pair; } finally { } }", true)]
    [InlineData("public object Get(bool change) { var pair = ((object)_items, 0); object other = 0; ref var alias = ref (change ? ref pair.Item1 : ref other); (pair.Item1, alias) = ((object)_items, (object)1); return pair; }", true)]
    public Task Analyze_Should_UseReachingRefBindings_When_ReadingOrWritingTuples(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Repeated conditional ref bindings reuse the same tuple storage")]
    [InlineData("_items", true)]
    [InlineData("1", false)]
    public Task Analyze_Should_ReuseStorageAcrossConditionalRefBindings(string payload, bool reports)
    {
        const int aliasCount = 36;
        var aliases = string.Join(Environment.NewLine, Enumerable.Range(1, aliasCount).Select(index =>
            $"ref var alias{index} = ref (choose ? ref alias{index - 1} : ref alias{index - 1});"));
        var member = $$"""
            public void Get(bool choose, out object item)
            {
                var pair = ((object){{payload}}, 0);
                ref var alias0 = ref pair;
                {{aliases}}
                (item, _) = alias{{aliasCount}};
            }
            """;

        return CheckReturnedCollectionAsync(member, reports);
    }
}
