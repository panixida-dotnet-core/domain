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

    [Theory(DisplayName = "Downcasts expose mutable collection types behind read-only return signatures")]
    [InlineData("(List<Id>)value", true)]
    [InlineData("value as List<Id>", true)]
    [InlineData("(Id[])value", true)]
    [InlineData("(IReadOnlyCollection<Id>)value", false)]
    [InlineData("(List<Id>?)null", false)]
    [InlineData("(IReadOnlyCollection<Id>)_items.AsReadOnly()", false)]
    public Task Analyze_Should_CheckMutableTargetOfCollectionDowncasts(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($"public IReadOnlyCollection<Id>? Get(object value) => {expression};", reports);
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

    [Theory(DisplayName = "Immutable collection aliases preserve known copied elements")]
    [InlineData("var values = ImmutableList.Create<object>(1); GC.KeepAlive(values); return values.ToImmutableArray();", false)]
    [InlineData("var values = ImmutableList.Create<object>(_items); GC.KeepAlive(values); return values.ToImmutableArray();", true)]
    [InlineData("var values = ImmutableList.Create<object>(1); values = values.Add(_items); return values.ToImmutableArray();", true)]
    [InlineData("var values = new List<object> { 1 }; KeepValues(values); return values.ToImmutableArray();", true)]
    public Task Analyze_Should_InspectImmutableLocalsAcrossUnknownCalls(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public ImmutableArray<object> Get() { {{body}} }

            private void KeepValues(List<object> values) => values.Add(_items);
            """, reports);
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

    [Theory(DisplayName = "Enumerable identity preserves whether its receiver exposes a collection")]
    [InlineData("public IEnumerable<Id> Get() => _items.AsReadOnly().AsEnumerable();", false)]
    [InlineData("public IEnumerable<Id> Get() => Enumerable.AsEnumerable(_items);", true)]
    [InlineData("public IEnumerable<object> Get() => ImmutableArray.Create<object>(_items).AsEnumerable();", true)]
    [InlineData("public IEnumerable<Id> Get() => AsEnumerable(_items.AsReadOnly()); private static IEnumerable<Id> AsEnumerable(IEnumerable<Id> source) => source;", true)]
    public Task Analyze_Should_PreserveProtectionThroughAsEnumerable(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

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

    [Theory(DisplayName = "Returns follow stable collection locals in ordinary methods")]
    [InlineData("public IReadOnlyCollection<Id> Get() { IReadOnlyCollection<Id> result = _items.AsReadOnly(); return result; }", false)]
    [InlineData("public IReadOnlyCollection<Id> Get() { IReadOnlyCollection<Id> result = _items; return result; }", true)]
    [InlineData("public object Get() { IReadOnlyCollection<Id> wrapper = _items.AsReadOnly(); object result = wrapper; return result; }", false)]
    [InlineData("public object Get() { IReadOnlyCollection<Id> source = _items; object result = source; return result; }", true)]
    [InlineData("public IReadOnlyCollection<Id> Get() { IReadOnlyCollection<Id> result = _items.AsReadOnly(); result = _items; return result; }", true)]
    [InlineData("public IReadOnlyCollection<Id> Get() { IReadOnlyCollection<Id> result; result = _items; return result; }", true)]
    [InlineData("public IReadOnlyCollection<Id> Get() { IReadOnlyCollection<Id> result = _items.AsReadOnly(); Replace(ref result); return result; } private void Replace(ref IReadOnlyCollection<Id> result) => result = _items;", true)]
    public Task Analyze_Should_FollowStableCollectionLocals_When_ReturningCollections(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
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

    [Theory(DisplayName = "Read-only wrappers preserve the exposure of local source elements")]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { _items }; IReadOnlyCollection<object> result = values.AsReadOnly(); return result; }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; IReadOnlyCollection<object> result = values.AsReadOnly(); return result; }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.AsReadOnly(); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.Contains(1); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.IndexOf(1); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.Any(); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.ToArray(); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.ToList(); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.ToImmutableArray(); return values.AsReadOnly(); }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { _items }; _ = values.ToImmutableArray(); return values.AsReadOnly(); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new CustomList(_items); _ = values.ToArray(); return values.AsReadOnly(); } private sealed class CustomList(List<Id> items) : List<object> { public new object[] ToArray() { Add(items); return []; } }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = Copy(values, _items); return values.AsReadOnly(); } private static object[] Copy(List<object> source, object value) { source.Add(value); return source.ToArray(); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { _items }; _ = values.Count(); return values.AsReadOnly(); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = new List<object> { new Probe(_items) }.Contains(values); return values.AsReadOnly(); } private sealed class Probe(List<Id> items) { public override bool Equals(object? other) { ((List<object>)other!).Add(items); return true; } public override int GetHashCode() => 0; }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = Enumerable.Contains<object>(new object[] { new Probe(_items) }, values); return values.AsReadOnly(); } private sealed class Probe(List<Id> items) { public override bool Equals(object? other) { ((List<object>)other!).Add(items); return true; } public override int GetHashCode() => 0; }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new CustomList(); _ = values.Contains(_items); return values.AsReadOnly(); } private sealed class CustomList : List<object> { public new bool Contains(object item) { Add(item); return true; } }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = values.Any(_ => { values.Add(_items); return true; }); return values.AsReadOnly(); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; _ = new MutatingObserver(values, _items); return values.AsReadOnly(); } private sealed class MutatingObserver { public MutatingObserver(List<object> values, List<Id> items) => values.Add(items); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new CustomList(_items); Observer observer = values; return values.AsReadOnly(); } private sealed class CustomList(List<Id> items) : List<object> { public List<Id> Items { get; } = items; } private sealed class Observer { public static implicit operator Observer(CustomList values) { values.Add(values.Items); return new Observer(); } }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; var result = values.AsReadOnly(); values.Add(_items); return result; }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; values[0] = _items; return values.AsReadOnly(); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; var alias = values; var result = values.AsReadOnly(); alias[0] = _items; return result; }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1 }; if (values.Count > 0) return values.AsReadOnly(); return ImmutableArray<object>.Empty; }", false)]
    [InlineData("public IReadOnlyCollection<object> Get() { object[] values = [_items]; return Array.AsReadOnly(values); }", true)]
    [InlineData("public IReadOnlyCollection<object> Get() { object[] values = [1]; _ = Array.AsReadOnly(values); return Array.AsReadOnly(values); }", false)]
    [InlineData("public IReadOnlyCollection<Id> Get() { var values = new List<Id>(); var result = values.AsReadOnly(); values.Add(new Id(Guid.Empty)); return result; }", false)]
    public Task Analyze_Should_ReadStableLocalElements_When_ReturningAReadOnlyWrapper(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Branching ordinary locals reuse collection exposure results")]
    [InlineData(false)]
    [InlineData(true)]
    public Task Analyze_Should_ReuseExposure_When_LocalInitializersBranch(bool copied)
    {
        const int localCount = 36;
        var initial = copied ? "new List<object> { 1 }" : "_items.AsReadOnly()";
        var locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"var value{index} = choose ? value{index - 1} : value{index - 1};"));
        var returnValue = copied ? $"value{localCount}.AsReadOnly()" : $"value{localCount}";
        var member = $$"""
            public object Get(bool choose)
            {
                var value0 = {{initial}};
                {{locals}}
                return {{returnValue}};
            }
            """;

        return CheckReturnedCollectionAsync(member, reports: false);
    }

    [Theory(DisplayName = "Collection returns expose only protected collections")]
    [InlineData("public IReadOnlyCollection<Id> Items => _items;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => _items.AsReadOnly();", false)]
    [InlineData("internal IReadOnlyCollection<Id> Items => _items;", true)]
    [InlineData("protected internal IReadOnlyCollection<Id> Items => _items;", true)]
    [InlineData("protected IReadOnlyCollection<Id> Items => _items;", false)]
    [InlineData("IReadOnlyCollection<Id> IView.Items => _items;", true)]
    [InlineData("public object Items => _items;", true)]
    [InlineData("public object Items => _items.AsReadOnly();", false)]
    [InlineData("public object Items => Array.Empty<Id>();", true)]
    [InlineData("public object Items => (IReadOnlyCollection<Id>)_items;", true)]
    [InlineData("public object Items => _items.Count > 0 ? _items.AsReadOnly() : new List<Id>();", true)]
    [InlineData("public object Items => _items.Count > 0 ? new List<Id>() : _items.AsReadOnly();", true)]
    [InlineData("public IReadOnlyCollection<Id>? Items => _items.Count > 0 ? _items.AsReadOnly() : null;", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => _items.Count > 0 ? _items.AsReadOnly() : throw new InvalidOperationException();", false)]
    [InlineData("public object Items => (IReadOnlyCollection<Id>?)null ?? _items;", true)]
    [InlineData("public object Items => (IReadOnlyCollection<Id>?)null ?? _items.AsReadOnly();", false)]
    [InlineData("public object Items => GetItems() ?? _items.AsReadOnly(); private IReadOnlyCollection<Id>? GetItems() => _items;", true)]
    [InlineData("public object Items => _items.Count switch { 0 => _items.AsReadOnly(), _ => _items };", true)]
    [InlineData("public object Items => default(IReadOnlyCollection<Id>);", false)]
    [InlineData("public object Items => new HashSet<Id>().AsReadOnly();", false)]
    [InlineData("public object Items => Array.AsReadOnly(new Queue<Id>().ToArray());", false)]
    [InlineData("public object Items => _items.ToFrozenSet();", false)]
    [InlineData("public object Items => ImmutableArray.Create<object>(_items);", true)]
    [InlineData("public ImmutableArray<ICloneable> Items => ImmutableArray.Create<ICloneable>(new Id[1]);", true)]
    [InlineData("public ImmutableArray<ICloneable> Items => ImmutableArray.Create<ICloneable>(\"value\");", false)]
    [InlineData("public object Items => Array.AsReadOnly<object>(new object[] { 1 });", false)]
    [InlineData("public object Items => Array.AsReadOnly<object>(new object[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<object> Get(bool flag) => Array.AsReadOnly(flag ? new object[] { _items } : new object[] { 1 });", true)]
    [InlineData("public ReadOnlyCollection<object> Get(bool flag) => Array.AsReadOnly(flag ? new object[] { 1 } : new object[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<object> Get(bool flag) => Array.AsReadOnly(flag ? new object[] { 1 } : new object[] { 2 });", false)]
    [InlineData("public object Items => Array.AsReadOnly((object[]?)new object[] { _items } ?? new object[] { 1 });", true)]
    [InlineData("public ReadOnlyCollection<object> Get(object[]? source) => Array.AsReadOnly(source ?? new object[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<object> Get(object[]? source) => Array.AsReadOnly(source ?? new object[] { 1 });", false)]
    [InlineData("public ReadOnlyCollection<object> Get(int value) => Array.AsReadOnly(value switch { 0 => new object[] { 1 }, _ => new object[] { _items } });", true)]
    [InlineData("public object Items => Array.AsReadOnly<object>(new List<Id>[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<object> Get(object[] source) => Array.AsReadOnly(source);", false)]
    [InlineData("public object Items => new ReadOnlyCollection<object>(new List<object> { _items });", true)]
    [InlineData("public object Items => new ReadOnlyCollection<object>(new List<object> { 1 });", false)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new List<object>(new object[] { _items }));", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new List<object>(new object[] { 1 }));", false)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new List<object>(1));", false)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new NonCopyingList([_items]));", false)]
    [InlineData("public ReadOnlySet<object> Items => new(new HashSet<object>(new object[] { _items }));", true)]
    [InlineData("public RecordBoxWithCollection<IReadOnlyCollection<Id>> Items => new(_items.AsReadOnly());", true)]
    [InlineData("public ComputedRecordBox Items => new ComputedRecordBox(_items);", false)]
    [InlineData("public Model Items => new() { _hidden = _items }; private object _hidden = 0;", false)]
    [InlineData("public Model Items => new() { Hidden = { _items } }; private List<object> Hidden { get; } = [];", false)]
    [InlineData("public dynamic Items => new { Value = (object)_items };", true)]
    [InlineData("public object Items => new { Value = (object)_items }.Value;", true)]
    [InlineData("public object Items => new { Value = (object)_items, Other = (object)1 }.Other;", false)]
    [InlineData("public object Items => new { Nested = new { Value = (object)_items } }.Nested.Value;", true)]
    [InlineData("public object Items => new { Value = new { Inner = (object)_items } };", true)]
    [InlineData("public object Items => new { Value = (object)_items.AsReadOnly(), Count = _items.Count };", false)]
    [InlineData("public object Items => new object[] { _items }[0];", true)]
    [InlineData("public object Items => new object[] { 1, _items }[0];", false)]
    [InlineData("public object Get(int index) => new object[] { 1, _items }[index];", true)]
    [InlineData("public object Items => new object[,] { { 1, 2 }, { _items, 3 } }[1, 0];", true)]
    [InlineData("public object Items => new object[,] { { 1, 2 }, { _items, 3 } }[0, 0];", false)]
    [InlineData("public object Get(int row) => new object[,] { { 1, _items }, { 2, 3 } }[row, 0];", false)]
    [InlineData("public object Items => ((object[])[_items, 1])[0];", true)]
    [InlineData("public object Items => ((object[])[_items, 1])[1];", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }[0];", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(IReadOnlyCollection<Id>[] items) => items[0];", true)]
    [InlineData("public object Items => ImmutableArray.Create<object>(_items, 1)[0];", true)]
    [InlineData("public object Items => ImmutableArray.Create<object>(_items, 1)[1];", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly())[0];", false)]
    [InlineData("public object Items => new List<object> { 1, _items }[1];", true)]
    [InlineData("public object Items => new List<object> { 1, _items }[0];", false)]
    [InlineData("public object Items => Array.AsReadOnly(new object[] { _items, 1 })[0];", true)]
    [InlineData("public object Items => new ReadOnlyCollection<object>(new List<object> { _items, 1 })[1];", false)]
    [InlineData("public object Get(object? value) => value ??= _items;", true)]
    [InlineData("public object Get(object?[] values) => values[0] ??= _items;", true)]
    [InlineData("public object Get() => (new object?[1])[0] ??= _items;", true)]
    [InlineData("public object Get() => new { _items };", true)]
    [InlineData("public object Items => LegacyFactory.Create(__arglist(1));", false)]
    [InlineData("public ReadOnlyCollection<object> Items => new List<object> { _items }.AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new List<object> { 1 }.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object>? Items => new List<object> { _items }?.AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object>? Items => new List<object> { 1 }?.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object>? Items => ((List<object>?)null)?.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object>? Items => new List<object> { _items }?.AsReadOnly()?.ToList().AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new(((List<object>?)new List<object> { _items })?.ToArray() ?? []);", true)]
    [InlineData("public string? Items => new List<object> { _items }?.ToString();", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Get(ImmutableList<IReadOnlyCollection<Id>>.Builder builder) => builder.ToImmutable();", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty;", false)]
    [InlineData("public ImmutableHashSet<object> Items => ImmutableHashSet<object>.Empty.WithComparer(new CollectionComparer()); private sealed class CollectionComparer : List<Id>, IEqualityComparer<object> { public new bool Equals(object? x, object? y) => object.Equals(x, y); public int GetHashCode(object obj) => 0; }", true)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items, 1).Slice(0, 1);", true)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items, 1).Slice(1, 1);", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Slice(0, 1);", false)]
    [InlineData("public ReadOnlyCollection<object> Get(List<object> source) => Array.AsReadOnly(source.ToArray());", false)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(new List<object> { _items }.ToArray());", true)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(new List<object> { 1 }.ToArray());", false)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(Enumerable.ToArray(new List<object> { _items }));", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new(Enumerable.ToList(new object[] { _items }));", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new ReadOnlyCollection<object>(new List<object> { _items }));", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new ReadOnlyCollection<object>(new List<object> { _items.AsReadOnly() }));", false)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => new(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => new(new IReadOnlyCollection<Id>[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => new(new ReadOnlyCollection<IReadOnlyCollection<Id>>(new List<IReadOnlyCollection<Id>> { _items.AsReadOnly() }));", false)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Get(IReadOnlyCollection<Id>[] items) => new(items);", true)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => Array.AsReadOnly(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => Array.AsReadOnly(new IReadOnlyCollection<Id>[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => new List<IReadOnlyCollection<Id>> { _items.AsReadOnly() }.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<IReadOnlyCollection<Id>> Items => new List<IReadOnlyCollection<Id>> { _items }.AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(ImmutableArray.Create<object>(_items).ToArray());", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => [];", true)]
    [InlineData("public ImmutableArray<Id> Items => [default];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [_items.AsReadOnly()];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [_items.AsReadOnly(), _items];", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [.. new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [.. new IReadOnlyCollection<Id>[] { _items }];", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [.. ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly())];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get(IReadOnlyCollection<Id>[] items) => [.. items];", true)]
    [InlineData("public ImmutableArray<object> Items => [_items];", true)]
    [InlineData("public ImmutableArray<object> Items => [.. new object[] { _items }];", true)]
    [InlineData("public object Items => Array.AsReadOnly<object>([_items]);", true)]
    [InlineData("public IReadOnlyCollection<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items);", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly());", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly(), _items);", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create(new IReadOnlyCollection<Id>[] { _items });", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get(IReadOnlyCollection<Id> items) => ImmutableArray.Create(items);", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get(IReadOnlyCollection<Id>[] items) => ImmutableArray.Create(items);", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get(object items) => ImmutableArray.CreateRange((IEnumerable<IReadOnlyCollection<Id>>)items);", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly());", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList.CreateRange(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList.CreateRange(new IReadOnlyCollection<Id>[] { _items });", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Get(bool flag) => ImmutableList.CreateRange(flag ? new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } : []);", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList.CreateRange(ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly()));", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items }.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get(IReadOnlyCollection<Id>[] items) => items.ToImmutableArray();", true)]
    [InlineData("public FrozenSet<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.ToFrozenSet();", false)]
    [InlineData("public FrozenSet<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items }.ToFrozenSet();", true)]
    [InlineData("public object Items => new object[] { _items, 1 }.ToImmutableArray()[1];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.ToList().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => Create<IReadOnlyCollection<Id>>(_items.AsReadOnly()); private static ImmutableArray<T> Create<T>(T value) => [];", true)]
    [InlineData("public IReadOnlyCollection<ReadOnlyCollection<Id>> Items => ImmutableArray.Create(_items.AsReadOnly());", false)]
    [InlineData("public object Items => (item: (object)_items, count: 1).item;", true)]
    [InlineData("public object Items => (nested: (item: (object)_items, count: 1), other: 2).nested.item;", true)]
    [InlineData("public object Items => (nested: (item: (object)_items, count: (object)1), other: 2).nested.count;", false)]
    [InlineData("public object Items => GetRaw(); private List<Id> GetRaw() => _items;", true)]
    [InlineData("public object Items => GetUnproven(); private IEnumerable<Id> GetUnproven() => _items.AsReadOnly();", true)]
    [InlineData("public object Items => GetProtected(); private ReadOnlyCollection<Id> GetProtected() => _items.AsReadOnly();", false)]
    [InlineData("public object Items => (CustomResult)_items;", true)]
    [InlineData("public object Items => (CustomResult)default(Id);", false)]
    [InlineData("public IEnumerable<object> Get() { yield return _items; }", true)]
    [InlineData("public IEnumerable<IReadOnlyCollection<Id>> Get() { yield return _items.AsReadOnly(); }", false)]
    [InlineData("public IEnumerable<Id> Get() { foreach (var item in _items) yield return item; }", false)]
    [InlineData("public IReadOnlyCollection<Id> this[int index] { get { return _items; } }", true)]
    [InlineData("public IReadOnlyCollection<Id> this[int index] => _items.AsReadOnly();", false)]
    [InlineData("public object Get() { object Local() => _items; return Local().GetHashCode(); }", false)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; } = new List<Id>();", true)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>());", false)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>()); private void Change() => Items = _items;", true)]
    [InlineData("public readonly IReadOnlyCollection<Id> Items = new List<Id>();", true)]
    [InlineData("public readonly IReadOnlyCollection<Id> Items = Array.AsReadOnly(Array.Empty<Id>());", false)]
    [InlineData("public object Get() => ((IReadOnlyList<object>)[1, _items])[0];", false)]
    [InlineData("public object Get() => Array.Empty<object>().ToList()[0];", false)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.AsReadOnly()[1];", false)]
    [InlineData("public object Get() => Array.AsReadOnly(new object[] { _items, 1 })[1];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[1U];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[1L];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[1UL];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[ulong.MaxValue];", false)]
    [InlineData("public object Get() => ((object[])[..new object[] { _items }])[0];", true)]
    [InlineData("public object Get() => (new object[2])[0];", false)]
    [InlineData("public object Get() { var local = new { Items = (object)_items }; return local.Items; }", true)]
    [InlineData("public object Get() { var local = new { Items = (object)_items.AsReadOnly() }; return local.Items; }", false)]
    [InlineData("public object Get() { var local = new { Items = (object)_items }; var alias = local; return alias.Items; }", true)]
    [InlineData("public object Get() { var local = new { Items = (object)_items }; local = new { Items = (object)1 }; return local.Items; }", false)]
    [InlineData("public object Get() => (new { Inner = new { Items = (object)_items } }).Inner.Items;", true)]
    [InlineData("public ImmutableArray<List<Id>> Get() => new[] { _items }.ToImmutableArray();", true)]
    [InlineData("public ReadOnlyCollection<List<Id>> Get() => new(new[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<List<Id>> Get() => Array.AsReadOnly(new[] { _items });", true)]
    [InlineData("public object Get() => new SortedList<int, object> { Capacity = 1 }[0];", false)]
    [InlineData("public object Get() => new List<object> { Capacity = 1 }[0];", false)]
    [InlineData("public object Get() => new List<object>(CapacitySource())[0]; private IEnumerable<object> CapacitySource() => new object[] { 1 };", false)]
    [InlineData("public object Get() => ToImmutableArray(); private ImmutableArray<Id> ToImmutableArray() => [];", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(List<IReadOnlyCollection<Id>> items) => items[0];", true)]
    [InlineData("public object Get() { var local = new { Inner = new { Items = (object)_items } }; return local.Inner.Items; }", true)]
    [InlineData("public object Get() { var local = Pass(new { Inner = new { Items = (object)1 } }); return local.Inner.Items; } private static T Pass<T>(T input) => input;", false)]
    [InlineData("public object Get() => new List<object>(capacity: 1)[0];", false)]
    [InlineData("public object Get() => new ReadOnlyCollection<object>(new List<object> { _items, 1 })[1];", false)]
    [InlineData("public object Get() => new SortedList<int, object>(capacity: 1) { {0, _items} }[1];", true)]
    [InlineData("public object Get() => new CustomResult().Result; public sealed class CustomResult { public object Result => 1; }", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(IEnumerable<IReadOnlyCollection<Id>> items) => items.ToArray()[0];", true)]
    [InlineData("public object Get() => (new object[2]).ToList()[0];", false)]
    [InlineData("public ImmutableArray<List<Id>> Get() => [_items];", true)]
    [InlineData("public object Get() => Empty[0]; private static ImmutableArray<object> Empty { get; set; } = [];", false)]
    [InlineData("public object Get() => Empty[0]; private static ImmutableArray<object> Empty = [];", false)]
    [InlineData("public object Get() => new SortedList<int, object> { {\"0\", _items} }[0];", false)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(new object[] { _items }, 0, 1)[0];", true)]
    [InlineData("public ImmutableArray<object> Get() => Empty().ToImmutableArray(); private object[] Empty() => [];", false)]
    [InlineData("public PatternCollection Get() => [1, _items];", true)]
    [InlineData("public PatternCollection Get() => [1, _items.AsReadOnly()];", false)]
    [InlineData("public int[] Get() => [1, 2];", true)]
    [InlineData("public ImmutableArray<object> Get() => Skip(0).ToImmutableArray(); private IEnumerable<object> Skip(int count) => [1];", false)]
    [InlineData("public object Get() => First(); private object First() => 1;", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, -1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(int count) => Enumerable.Repeat<object>(_items, count).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items.AsReadOnly(), 1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Repeat(_items, 1).ToImmutableArray(); private IEnumerable<object> Repeat(object value, int count) => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select<int, object>(_ => { object Local() => _items; Func<object> nested = () => _items; return 1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Select().ToImmutableArray(); private IEnumerable<object> Select() => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => Values.ToImmutableArray(); private IEnumerable<object> Values => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => Keys.ToImmutableArray(); private IEnumerable<object> Keys => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => Values.ToImmutableArray(); private static IEnumerable<object> Values => [1];", false)]
    [InlineData("public object Get() => ((object[])new List<Id>[] { _items })[0];", true)]
    [InlineData("public object Get() => ((object[])new List<Id>[] { _items })[1];", false)]
    [InlineData("public object Get() => ((object[])(object)new List<Id>[] { _items })[0];", true)]
    public Task Analyze_Should_CheckCollectionProtection_When_UsingCollectionReturns(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
