namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "ValueTask wrappers preserve the result of a known task")]
    [InlineData("public object Get() => new ValueTask<object>(Task.FromResult<object>(_items)).Result;", true)]
    [InlineData("public object Get() => new ValueTask<object>(Task.FromResult<object>(_items.AsReadOnly())).Result;", false)]
    [InlineData("public object Get(Task<object> input) => new ValueTask<object>(input).Result;", false)]
    [InlineData("public ImmutableArray<object> Get() => new ValueTask<object[]>(Task.FromResult(new object[] { _items })).Result.ToImmutableArray();", true)]
    [InlineData("public object Get(bool choose) => new ValueTask<object>(choose ? Task.FromResult<object>(_items) : Task.FromResult<object>(1)).Result;", true)]
    public Task Analyze_Should_FollowTasksWrappedByValueTask(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Task result analysis follows the reachable task alternatives")]
    [InlineData("public object Get(bool choose) => (choose ? Task.FromResult<object>(_items) : Task.FromResult<object>(0)).Result;", true)]
    [InlineData("public object Get() => (false ? Task.FromResult<object>(_items) : Task.FromResult<object>(0)).Result;", false)]
    [InlineData("public object Get(Task<object> unknown, bool choose) => (choose ? unknown : Task.FromResult<object>(_items)).GetAwaiter().GetResult();", true)]
    [InlineData("public async Task<object> Get(bool choose) => await (choose ? new ValueTask<object>(_items) : new ValueTask<object>(0)).ConfigureAwait(false);", true)]
    [InlineData("public object Get(Task<object>? unknown) => (unknown ?? Task.FromResult<object>(_items)).Result;", true)]
    [InlineData("public object Get(bool choose) => (choose switch { true => Task.FromResult<object>(0), false => Task.FromResult<object>(_items) }).Result;", true)]
    [InlineData("public object Get(bool choose) => (choose ? Task.FromResult(new RecordBox(1)) : Task.FromResult(new RecordBox(_items))).Result.Value;", true)]
    [InlineData("public object Get(bool choose, Task<RecordBox> unknown) => (choose ? unknown : Task.FromResult(new RecordBox(1))).Result.Value;", false)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => (choose ? Task.FromResult(new object[] { _items }) : Task.FromResult(new object[] { 1 })).Result.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool choose, Task<object[]> unknown) => (choose ? unknown : Task.FromResult(new object[] { 1 })).Result.ToImmutableArray();", false)]
    [InlineData("public object Get(bool choose) => (choose ? Task.FromResult(new object[] { _items, 1 }) : Task.FromResult(new object[] { 1, 2 })).Result[1];", false)]
    [InlineData("public object Get(bool choose) => (choose ? Task.FromResult(new object[] { _items, 1 }) : Task.FromResult(new object[] { 1, 2 })).Result[0];", true)]
    [InlineData("public object Get(bool choose, Task<object[]> unknown) => (choose ? unknown : Task.FromResult(new object[] { 1 })).Result[0];", false)]
    public Task Analyze_Should_FollowTaskReceiverAlternatives(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Fact(DisplayName = "Task result reads reuse shared receiver alternatives")]
    public Task Analyze_Should_ReuseTaskReceiverAlternatives()
    {
        const int localCount = 30;
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"var task{index} = choose ? task{index - 1} : task{index - 1};"));

        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                var task0 = Task.FromResult<object>(1);
                {{locals}}
                return task{{localCount}}.Result;
            }
            """, reports: false);
    }

    [Theory(DisplayName = "Copied elements follow known task results")]
    [InlineData("public ImmutableArray<object> Get() => Task.FromResult(new object[] { _items }).Result.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Task.FromResult(new object[] { _items.AsReadOnly() }).Result.ToImmutableArray();", false)]
    [InlineData("public async Task<ImmutableArray<object>> Get() => (await Task.FromResult(new object[] { _items })).ToImmutableArray();", true)]
    [InlineData("public ReadOnlyCollection<object> Get() => Array.AsReadOnly(new ValueTask<object[]>(new object[] { _items }).Result);", true)]
    [InlineData("public ImmutableArray<object> Get() { var values = new object[] { 1 }; var task = Task.FromResult(values); values[0] = _items; return task.Result.ToImmutableArray(); }", true)]
    public Task Analyze_Should_CopyElementsFromKnownTaskResults(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Indexed receivers preserve known task payloads")]
    [InlineData("public object Get() => Task.FromResult(new object[] { _items }).Result[0];", true)]
    [InlineData("public object Get() => Task.FromResult(new object[] { _items, 1 }).Result[1];", false)]
    [InlineData("public async Task<object> Get() => (await Task.FromResult(new object[] { _items }))[0];", true)]
    [InlineData("public object Get() => new ValueTask<List<object>>(new List<object> { _items, 1 }).Result[1];", false)]
    [InlineData("public object Get() => new ValueTask<List<object>>(new List<object> { _items, 1 }).Result[0];", true)]
    [InlineData("public object Get() { var values = new object[] { 1 }; var task = Task.FromResult(values); values[0] = _items; return task.Result[0]; }", true)]
    [InlineData("public object Get() => new[] { Task.FromResult(KeyValuePair.Create(0, (object)_items)).Result }.ToImmutableDictionary()[0];", true)]
    public Task Analyze_Should_CheckIndexedTaskResults(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
