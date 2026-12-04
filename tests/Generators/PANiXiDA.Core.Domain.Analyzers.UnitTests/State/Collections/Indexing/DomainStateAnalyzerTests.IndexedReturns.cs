namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Indexed list returns follow stable local receivers and selected elements")]
    [InlineData("var values = new List<object> { _items, 1 }; return values[1];", false)]
    [InlineData("var values = new List<object> { _items, 1 }; return values[0];", true)]
    [InlineData("var values = new List<object> { _items, 1 }; var alias = values; return alias[1];", false)]
    [InlineData("List<object> values = [_items, 1]; return values[1];", false)]
    [InlineData("var values = new List<object> { _items, 1 }; values[1] = _items; return values[1];", true)]
    [InlineData("var values = choose ? new List<object> { _items, 1 } : new List<object> { 2, 3 }; return values[1];", false)]
    [InlineData("var values = choose ? new List<object> { 1, 2 } : new List<object> { 3, _items }; return values[1];", true)]
    public Task Analyze_Should_FollowOrdinaryListElements(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose) { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Array element returns follow stable local arrays and guard against changed contents")]
    [InlineData("var values = new object[] { _items }; return values[0];", true)]
    [InlineData("var values = new object[] { _items.AsReadOnly() }; return values[0];", false)]
    [InlineData("var values = new object[] { _items, 1 }; _ = values[0]; return values[1];", false)]
    [InlineData("var values = new object[,] { { 1, _items } }; return values[0, 1];", true)]
    [InlineData("object[] values = [_items, 1]; return values[0];", true)]
    [InlineData("var values = new object[] { 1 }; values[0] = _items; return values[0];", true)]
    [InlineData("var values = new object[] { 1 }; var alias = values; alias[0] = _items; return values[0];", true)]
    [InlineData("var values = new object[] { 1 }; ref var cell = ref values[0]; cell = _items; return values[0];", true)]
    public Task Analyze_Should_FollowOrdinaryArrayElements(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get() { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Array.GetValue inspects the selected element behind its object return type")]
    [InlineData("return new object[] { _items }.GetValue(0);", true)]
    [InlineData("return new object[] { _items, 1 }.GetValue(1L);", false)]
    [InlineData("Array values = new object[,] { { 1, _items } }; return values.GetValue(index2: 1, index1: 0);", true)]
    [InlineData("return new object[,] { { _items, 1 } }.GetValue(new[] { 0, 1 });", false)]
    [InlineData("return new object[,,,] { { { { _items } } } }.GetValue(0, 0, 0, 0);", true)]
    [InlineData("return new object[] { _items }.GetValue(indices);", true)]
    [InlineData("return new object[] { _items }.GetValue(indices.ToArray());", true)]
    [InlineData("return new object[] { _items, 1 }.GetValue([1]);", false)]
    [InlineData("return new object[] { _items }.GetValue([.. indices]);", true)]
    [InlineData("return new object[] { _items }.GetValue(Array.Empty<int>());", false)]
    [InlineData("return new object[] { _items }.GetValue(0, 0);", false)]
    [InlineData("return new object[] { _items.AsReadOnly() }.GetValue(0);", false)]
    [InlineData("return candidates.GetValue(0);", true)]
    [InlineData("return unknown.GetValue(0);", false)]
    [InlineData("return create().GetValue(0);", false)]
    [InlineData("return Array.Empty<object>().GetValue(0);", false)]
    [InlineData("return new object[] { new object[] { _items }.GetValue(0)! }.OfType<int>().ToImmutableArray();", false)]
    [InlineData("return new object[] { new object[] { _items }.GetValue(0)! }.OfType<List<Id>>().ToImmutableArray();", true)]
    [InlineData("var values = new object[] { _items, 1 }; _ = values.GetValue(0); return values.GetValue(1);", false)]
    [InlineData("return new[] { new object[] { _items } }.Select(values => { values[0] = 1; return values.GetValue(0); }).ToImmutableArray();", false)]
    public Task Analyze_Should_FollowArrayGetValue(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object? Get(int[] indices, List<Id>[] candidates, Array unknown, Func<Array> create) { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Array.Clone preserves both array exposure and shallow-copied element payloads")]
    [InlineData("public object Get() => new object[] { _items }.Clone();", true)]
    [InlineData("public object Get(Array values) => values.Clone();", true)]
    [InlineData("public object Get() => new int[] { 1 }.Clone();", true)]
    [InlineData("public object Get() => Array.AsReadOnly((object[])new object[] { _items }.Clone());", true)]
    [InlineData("public object Get() => Array.AsReadOnly((object[])new object[] { _items.AsReadOnly() }.Clone());", false)]
    [InlineData("public object? Get() => ((Array)new object[] { _items, 1 }.Clone()).GetValue(0);", true)]
    [InlineData("public object? Get() => ((Array)new object[] { _items, 1 }.Clone()).GetValue(1);", false)]
    [InlineData("public object Get() => new object[] { new object[] { _items }.Clone() }.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { new object[] { _items }.Clone() }.OfType<Array>().ToImmutableArray();", true)]
    [InlineData("public object Get() => new Custom().Clone(); private sealed class Custom { public object Clone() => 1; }", false)]
    public Task Analyze_Should_FollowArrayClones(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Array searches inspect the element chosen by the predicate")]
    [InlineData("public object? Get() => Array.Find(new object[] { _items }, _ => true);", true)]
    [InlineData("public object? Get() => Array.Find(new object[] { 1, _items }, _ => true);", false)]
    [InlineData("public object? Get() => Array.FindLast(new object[] { 1, _items }, _ => true);", true)]
    [InlineData("public object? Get() => Array.FindLast(new object[] { _items, 1 }, _ => true);", false)]
    [InlineData("public object? Get() => Array.Find(new object[] { _items }, _ => false);", false)]
    [InlineData("public object? Get(Predicate<object> match) => Array.FindLast(match: match, array: new object[] { _items, 1 });", true)]
    [InlineData("public object? Get(List<Id>[] source, Predicate<List<Id>> match) => Array.Find(source, match);", true)]
    [InlineData("public object Get() => new[] { Array.Find(new object[] { _items }, _ => true) }.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new[] { Array.FindLast(new object[] { _items }, _ => true) }.OfType<object>().ToImmutableArray();", true)]
    [InlineData("public object Get() => Find(new object[] { _items }, _ => true); private static object Find(object[] source, Predicate<object> match) => 1;", false)]
    public Task Analyze_Should_FollowArraySearches(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Array element reads inspect the selected index across receiver alternatives")]
    [InlineData("var values = choose ? new object[] { _items } : new object[] { 1 }; return values[0];", true)]
    [InlineData("var values = choose ? new object[] { _items, 1 } : new object[] { 2, 3 }; return values[1];", false)]
    [InlineData("var values = false ? new object[] { _items } : new object[] { 1 }; return values[0];", false)]
    [InlineData("var values = candidate ?? new object[] { _items }; return values[0];", true)]
    [InlineData("var values = candidate ?? new object[] { _items.AsReadOnly() }; return values[0];", false)]
    [InlineData("var values = choose switch { true => new object[] { 1 }, false => new object[] { _items } }; return values[0];", true)]
    [InlineData("var values = choose ? new object[,] { { 1, 2 } } : new object[,] { { _items, 3 } }; return values[0, 0];", true)]
    public Task Analyze_Should_FollowArrayElementsAcrossReceiverAlternatives(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, object[]? candidate) { {{body}} }
            """, reports);
    }

    [Fact(DisplayName = "Array element reads reuse shared local receiver alternatives")]
    public Task Analyze_Should_ReuseArrayElementReceiverAlternatives()
    {
        const int localCount = 30;
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"var values{index} = choose ? values{index - 1} : values{index - 1};"));

        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                var values0 = new object[] { _items, 1 };
                {{locals}}
                return values{{localCount}}[1];
            }
            """, reports: false);
    }

    [Theory(DisplayName = "Type filters narrow the potential contents of changed ordinary arrays")]
    [InlineData("var values = new object[] { 1 }; values[0] = _items; return new object[] { values[0] }.OfType<object>().ToImmutableArray();", true)]
    [InlineData("var values = new object[] { 1 }; values[0] = _items; return new object[] { values[0] }.OfType<List<Id>>().ToImmutableArray();", true)]
    [InlineData("var values = new object[] { 1 }; values[0] = _items; return new object[] { values[0] }.OfType<int>().ToImmutableArray();", false)]
    [InlineData("var values = new KeyValuePair<int, object>[] { new(0, 1) }; values[0] = new(0, _items); return new object[] { values[0] }.OfType<IComparable>().ToImmutableArray();", false)]
    public Task Analyze_Should_FilterUncertainOrdinaryArrayElements(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get() { {{body}} }
            """, reports);
    }
}
