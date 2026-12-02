namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Collection exposure follows writes through tuple ref aliases")]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); ref var slot = ref pair.Item2; slot = _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); ref var slot = ref pair.Item2; slot = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); ref var slot = ref pair.Item2; slot = _items; return pair.Item1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); ref var slot = ref pair.Item2; slot = _items; return slot; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); ref var slot = ref pair.Item2; ref var alias = ref slot; alias = _items; pair.Item2 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, (int, object))> Get() => new[] { 0 }.Select(_ => { var pair = (0, (1, (object)2)); ref var nested = ref pair.Item2; nested.Item2 = _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); ref readonly var slot = ref pair.Item2; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { (0, (object?)null) }.Select(pair => { ref var slot = ref pair.Item2; slot ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public (int, object) Get() { var pair = (0, (object)1); ref var slot = ref pair.Item2; slot = _items; return pair; }", true)]
    [InlineData("public (int, object) Get() { var pair = (0, (object)1); object other = 0; ref var slot = ref pair.Item2; slot = ref other; slot = _items; return pair; }", false)]
    [InlineData("public (int, object) Get() { var pair = (0, (object)1); object other = 0; ref var alias = ref other; ref var slot = ref pair.Item2; alias = ref other; slot = _items; return pair; }", true)]
    [InlineData("public (int, object) Get() { var pair = (0, (object)_items); object other = 0; ref var slot = ref other; slot = ref pair.Item2; return pair; }", true)]
    [InlineData("public (int, object) Get() { var pair = (0, (object)1); var values = new object[] { 1 }; foreach (ref var cell in values.AsSpan()) cell = 2; return pair; }", false)]
    public Task Analyze_Should_FollowTupleRefAliases_When_CheckingCollectionProtection(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
