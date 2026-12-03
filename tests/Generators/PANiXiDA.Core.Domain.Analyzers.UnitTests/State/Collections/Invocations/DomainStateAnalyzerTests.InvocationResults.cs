namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Erased collection arguments retain elements of multidimensional initializers")]
    [InlineData("new object[,] { { _items } }", true)]
    [InlineData("new object[,] { { 1, 2 }, { 3, _items } }", true)]
    [InlineData("new object[,,] { { { 1, _items } } }", true)]
    [InlineData("new object[,] { { 1, _items.AsReadOnly() } }", false)]
    public Task Analyze_Should_FlattenOpaqueArrayArguments(string source, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public ImmutableArray<object> Get() => Copy({{source}});
            private static ImmutableArray<object> Copy(System.Collections.IEnumerable source) => source.Cast<object>().ToImmutableArray();
            """, reports);
    }

    [Theory(DisplayName = "Opaque calls preserve collection elements passed through locals")]
    [InlineData("var values = new List<object> { _items }; return Copy(values);", true)]
    [InlineData("var values = new List<object> { _items.AsReadOnly() }; return Copy(values);", false)]
    [InlineData("var values = new List<object> { 1 }; values.Add(_items); return Copy(values);", true)]
    [InlineData("var values = new List<object> { _items }; IEnumerable<object> source = values; return Copy(source);", true)]
    public Task Analyze_Should_Track_OpaqueCollectionArguments(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public ImmutableArray<object> Get() { {{body}} }
            private static ImmutableArray<object> Copy(IEnumerable<object> source) => source.ToImmutableArray();
            """, reports);
    }

    [Fact(DisplayName = "Repeated alternatives in an opaque argument share their collection analysis")]
    public Task Analyze_Should_ReuseCollectionArgumentResults()
    {
        const int alternativeCount = 30;
        var declarations = Enumerable.Range(1, alternativeCount).Select(index =>
            $"var values{index} = chooseLeft ? values{index - 1} : values{index - 1};");

        return CheckReturnedCollectionAsync($$"""
            public ImmutableArray<object> Get(bool chooseLeft)
            {
                var values0 = new List<object> { _items.AsReadOnly() };
                {{string.Join(Environment.NewLine, declarations)}}
                return Copy(values{{alternativeCount}});
            }
            private static ImmutableArray<object> Copy(IEnumerable<object> source) => source.ToImmutableArray();
            """, reports: false);
    }

    [Theory(DisplayName = "Task result analysis follows stable task and awaiter locals")]
    [InlineData("public object Get() { var pending = Task.FromResult<object>(_items); return pending.Result; }", true)]
    [InlineData("public object Get() { var pending = Task.FromResult<object>(_items.AsReadOnly()); return pending.Result; }", false)]
    [InlineData("public object Get() { var pending = new ValueTask<object>(_items); var configured = pending.ConfigureAwait(false); return configured.GetAwaiter().GetResult(); }", true)]
    [InlineData("public object Get() { var pending = ValueTask.FromResult<object>(_items); var awaiter = pending.GetAwaiter(); return awaiter.GetResult(); }", true)]
    [InlineData("public async Task<object> Get() { var pending = Task.FromResult<object>(_items); return await pending; }", true)]
    [InlineData("public object Get() { var pending = Task.FromResult<object>(_items); pending = Task.FromResult<object>(1); return pending.Result; }", false)]
    [InlineData("public object Get() => GetResult(); private static object GetResult() => 1;", false)]
    [InlineData("public object Get() { var awaiter = new CustomAwaiter(); return awaiter.GetResult(); } private sealed class CustomAwaiter { public object GetResult() => 1; }", false)]
    public Task Analyze_Should_ReadStableTaskLocals_When_CheckingCollectionProtection(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Collection exposure follows values returned by calls and awaited operations")]
    [InlineData("public Task<IReadOnlyCollection<Id>> Get() => Task.FromResult<IReadOnlyCollection<Id>>(_items);", true)]
    [InlineData("public Task<IReadOnlyCollection<Id>> Get() => Task.FromResult<IReadOnlyCollection<Id>>(_items.AsReadOnly());", false)]
    [InlineData("public Task<IReadOnlyCollection<Id>> Get(Task<IReadOnlyCollection<Id>> task) => task;", true)]
    [InlineData("public ValueTask<IReadOnlyCollection<Id>> Get() => ValueTask.FromResult<IReadOnlyCollection<Id>>(_items.AsReadOnly());", false)]
    [InlineData("public ValueTask<IReadOnlyCollection<Id>> Get() => ValueTask.FromResult<IReadOnlyCollection<Id>>(_items);", true)]
    [InlineData("public ValueTask<IReadOnlyCollection<Id>> Get() => new(_items.AsReadOnly());", false)]
    [InlineData("public ValueTask<IReadOnlyCollection<Id>> Get() => new(_items);", true)]
    [InlineData("public ValueTask<IReadOnlyCollection<Id>> Get(Task<IReadOnlyCollection<Id>> task) => new(task);", true)]
    [InlineData("public Task<IReadOnlyCollection<Id>> Get() => new ValueTask<IReadOnlyCollection<Id>>(_items.AsReadOnly()).AsTask();", false)]
    [InlineData("public Task<ReadOnlyCollection<Id>> Get() => Task.FromResult(_items.AsReadOnly());", false)]
    [InlineData("public Task<object> Get() => Task.FromResult<object>(_items);", true)]
    [InlineData("public object Items => Task.FromResult<object>(_items).Result;", true)]
    [InlineData("public object Items => ValueTask.FromResult<object>(_items).Result;", true)]
    [InlineData("public object Items => new ValueTask<object>(_items).AsTask().Result;", true)]
    [InlineData("public object Items => Task.FromResult<object>(_items).GetAwaiter().GetResult();", true)]
    [InlineData("public object Items => ValueTask.FromResult<object>(_items).ConfigureAwait(false).GetAwaiter().GetResult();", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => Task.FromResult<IReadOnlyCollection<Id>>(_items.AsReadOnly()).GetAwaiter().GetResult();", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => Task.FromResult<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Result;", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => new ValueTask<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Result;", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(Task<IReadOnlyCollection<Id>> task) => task.Result;", true)]
    [InlineData("public ValueTask<object> Get() => new(_items);", true)]
    [InlineData("public async IAsyncEnumerable<IReadOnlyCollection<Id>> Get() { await Task.Yield(); yield return _items; }", true)]
    [InlineData("public async IAsyncEnumerable<IReadOnlyCollection<Id>> Get() { await Task.Yield(); yield return _items.AsReadOnly(); }", false)]
    [InlineData("public async Task<object> Get() { await Task.Yield(); return _items; }", true)]
    [InlineData("public async Task<object> Get() => await Task.FromResult<object>(_items);", true)]
    [InlineData("public async Task<object> Get() => await Task.FromResult<object>(_items.AsReadOnly());", false)]
    [InlineData("public async Task<IReadOnlyCollection<Id>> Get() => await Task.FromResult<IReadOnlyCollection<Id>>(_items.AsReadOnly()).ConfigureAwait(false);", false)]
    [InlineData("public async Task<IReadOnlyCollection<Id>> Get() => await Task.FromResult<IReadOnlyCollection<Id>>(_items).ConfigureAwait(false);", true)]
    [InlineData("public async Task<object> Get() => await Task.FromResult<object>(_items).ConfigureAwait(false);", true)]
    [InlineData("public async Task<object> Get() => await new ValueTask<object>(_items.AsReadOnly()).ConfigureAwait(false);", false)]
    [InlineData("public async Task<List<Id>> Get() => await Task.FromResult(_items);", true)]
    [InlineData("public Task<object> Get() => new ValueTask<object>(_items).AsTask();", true)]
    [InlineData("public Task<List<Id>> Get() => Fetch(); private Task<List<Id>> Fetch() => Task.FromResult(_items);", true)]
    [InlineData("public async Task<object> Get() => await Fetch(); private Task<object> Fetch() => Task.FromResult<object>(1);", false)]
    [InlineData("public async Task<List<Id>> Get() => await Fetch(); private Task<List<Id>> Fetch() => Task.FromResult(_items);", true)]
    [InlineData("public object Get() => Task.FromResult<object>(_items).Result;", true)]
    [InlineData("public object Get() => Fetch().Result; private Task<object> Fetch() => Task.FromResult<object>(1);", false)]
    [InlineData("public object Get() => new ValueTask<object>(Task.FromResult<object>(1)).Result;", false)]
    [InlineData("public object Get() => Task.FromResult<object>(_items).ConfigureAwait(false).GetAwaiter().GetResult();", true)]
    [InlineData("public object Get() => new ValueTask<object>().Result;", false)]
    [InlineData("public object Get() => new TaskCompletionSource<object>().Task.Result;", false)]
    [InlineData("public object Get() => Task.FromResult<object>(_items).GetAwaiter().GetResult();", true)]
    [InlineData("public object Get() => new CustomAwaitable().GetAwaiter().GetResult(); public sealed class CustomAwaitable { public CustomAwaitable GetAwaiter() => this; public object GetResult() => 1; }", false)]
    [InlineData("public object Get() => FromValue(_items).ConfigureAwait(false); private Task<object> FromValue(object value) => Task.FromResult(value);", true)]
    public Task Analyze_Should_CheckCollectionProtection_When_UsingInvocationResults(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
