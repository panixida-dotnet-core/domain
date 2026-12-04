namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Task results follow the selected tuple field and its bindings")]
    [InlineData("(Task.FromResult<object>(_items), 0).Item1.Result", true)]
    [InlineData("(Task.FromResult<object>(_items.AsReadOnly()), 0).Item1.Result", false)]
    [InlineData("(choose ? unknown : (Task.FromResult<object>(_items), 0)).Item1.Result", true)]
    [InlineData("(choose ? unknown : (Task.FromResult<object>(1), 0)).Item1.Result", false)]
    [InlineData("(Task.FromResult(new object[] { _items, 1 }), 0).Item1.Result[1]", false)]
    [InlineData("(Task.FromResult(new object[] { _items, 1 }), 0).Item1.Result[0]", true)]
    [InlineData("new object[] { _items }.Select(value => (Task.FromResult(value), 0).Item1.Result).ToImmutableArray()", true)]
    [InlineData("new object[] { _items.AsReadOnly() }.Select(value => (Task.FromResult(value), 0).Item1.Result).ToImmutableArray()", false)]
    public Task Analyze_Should_FollowTasksFromTupleFields(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($"public object Get(bool choose, (Task<object>, int) unknown) => {expression};", reports);
    }

    [Theory(DisplayName = "Indexed collection receivers follow selected tuple fields")]
    [InlineData("(new object[] { _items }, 0).Item1[0]", true)]
    [InlineData("(new object[] { _items, 1 }, 0).Item1[1]", false)]
    [InlineData("(choose ? unknown : (new object[] { _items }, 0)).Item1[0]", true)]
    [InlineData("unknown.Item1[0]", false)]
    [InlineData("(new List<object> { 1, _items }, 0).Item1[1]", true)]
    [InlineData("(new Dictionary<int, object> { [0] = _items, [1] = 1 }, 0).Item1[1]", false)]
    [InlineData("(new Dictionary<int, object> { [0] = _items, [1] = 1 }, 0).Item1[0]", true)]
    [InlineData("new object[] { _items }.Select(value => (new object[] { value }, 0).Item1[0]).ToImmutableArray()", true)]
    public Task Analyze_Should_ReadIndexedCollectionsFromTupleFields(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($"public object Get(bool choose, (object[], int) unknown) => {expression};", reports);
    }

    [Theory(DisplayName = "Collection copies inspect selected tuple fields and respect type filters")]
    [InlineData("(new object[] { _items }, 0).Item1.ToImmutableArray()", true)]
    [InlineData("(new object[] { _items.AsReadOnly() }, 0).Item1.ToImmutableArray()", false)]
    [InlineData("(new object[] { _items }, 0).Item1.OfType<object>().ToImmutableArray()", true)]
    [InlineData("(new object[] { _items }, 0).Item1.OfType<CustomResult>().ToImmutableArray()", false)]
    [InlineData("(choose ? unknown : (new object[] { _items }, 0)).Item1.ToImmutableArray()", true)]
    public Task Analyze_Should_CopyCollectionsFromTupleFields(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($"public object Get(bool choose, (object[], int) unknown) => {expression};", reports);
    }

    [Theory(DisplayName = "Tuple member reads preserve selected fields across task results")]
    [InlineData("(choose ? Task.FromResult(((object)_items, (object)0)) : Task.FromResult(((object)1, (object)0))).Result.Item1", true)]
    [InlineData("(choose ? Task.FromResult(((object)_items, (object)0)) : Task.FromResult(((object)1, (object)0))).Result.Item2", false)]
    [InlineData("(choose ? unknown : Task.FromResult(((object)_items, (object)0))).Result.Item1", true)]
    [InlineData("(choose ? unknown : Task.FromResult(((object)1, (object)_items))).Result.Item1", false)]
    [InlineData("(choose ? unknown : Task.FromResult(((object)1, (object)_items))).GetAwaiter().GetResult().Item2", true)]
    public Task Analyze_Should_SelectTupleFieldFromTaskResults(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($"public object Get(bool choose, Task<(object, object)> unknown) => {expression};", reports);
    }

    [Theory(DisplayName = "Reference tuple reads follow stable local initializers")]
    [InlineData("var tuple = new Tuple<object>(_items); return tuple.Item1;", true)]
    [InlineData("var tuple = new Tuple<object>(_items.AsReadOnly()); return tuple.Item1;", false)]
    [InlineData("var tuple = Tuple.Create<object>(_items); var alias = tuple; return alias.Item1;", true)]
    [InlineData("var tuple = new Tuple<Tuple<object>>(new(_items)); return tuple.Item1.Item1;", true)]
    [InlineData("var tuple = Tuple.Create<int, int, int, int, int, int, int, object>(1, 2, 3, 4, 5, 6, 7, _items); return tuple.Rest.Item1;", true)]
    [InlineData("var tuple = new Tuple<int, int, int, int, int, int, int, Tuple<object, object>>(0, 0, 0, 0, 0, 0, 0, new(1, _items)); return tuple.Rest.Item2;", true)]
    [InlineData("var tuple = new Tuple<object>(_items); tuple = new Tuple<object>(1); return tuple.Item1;", false)]
    public Task Analyze_Should_FollowReferenceTupleLocals(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get() { {{body}} }
            """, reports);
    }

    [Fact(DisplayName = "A record member named Rest is read through its actual tuple value")]
    public Task Analyze_Should_FollowTupleInRecordMemberNamedRest()
    {
        return CheckReturnedCollectionAsync("""
            private sealed record Payload(Tuple<object> Rest);
            public object Get() => new Payload(new Tuple<object>(_items)).Rest.Item1;
            """, reports: true);
    }

    [Theory(DisplayName = "Reference tuple member reads preserve the selected receiver alternatives")]
    [InlineData("var tuple = choose ? new Tuple<object>(_items) : new Tuple<object>(1); return tuple.Item1;", true)]
    [InlineData("var tuple = choose ? Tuple.Create<object>(_items.AsReadOnly()) : Tuple.Create<object>(1); return tuple.Item1;", false)]
    [InlineData("var tuple = candidate ?? new Tuple<object>(_items); return tuple.Item1;", true)]
    [InlineData("var tuple = choose switch { true => Tuple.Create<object>(1), false => Tuple.Create<object>(_items) }; return tuple.Item1;", true)]
    [InlineData("var tuple = choose ? Tuple.Create(0, 0, 0, 0, 0, 0, 0, (object)_items) : new Tuple<int, int, int, int, int, int, int, Tuple<object>>(0, 0, 0, 0, 0, 0, 0, new(1)); return tuple.Rest.Item1;", true)]
    [InlineData("var tuple = choose ? Tuple.Create(0, 0, 0, 0, 0, 0, 0, (object)1) : new Tuple<int, int, int, int, int, int, int, Tuple<object>>(0, 0, 0, 0, 0, 0, 0, new(_items)); return tuple.Rest.Item1;", true)]
    [InlineData("var tuple = choose ? Tuple.Create(0, 0, 0, 0, 0, 0, 0, (object)1) : new Tuple<int, int, int, int, int, int, int, Tuple<object>>(0, 0, 0, 0, 0, 0, 0, new(_items.AsReadOnly())); return tuple.Rest.Item1;", false)]
    public Task Analyze_Should_FollowReferenceTupleMembersAcrossReceiverAlternatives(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, Tuple<object>? candidate) { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Tuple snapshots track fields from opaque properties and preserve known property values")]
    [InlineData("public object Get() { var pair = Pair; pair.Item2 = null; return pair; } private (int, List<Id>?) Pair => (0, _items);", false)]
    [InlineData("public object Get() { var pair = Pair; pair.Item1 = 1; return pair; } private (int, List<Id>?) Pair => (0, _items);", true)]
    [InlineData("public object Get() { var pair = Pair; pair.Item2.Item1 = null; return pair; } private (int, (List<Id>?, int)) Pair => (0, (_items, 0));", false)]
    [InlineData("public object Get() { var pair = new { Pair = (0, (object)_items) }.Pair; pair.Item1 = 1; return pair; }", true)]
    [InlineData("public object Get() { var pair = Task.FromResult((0, (object)_items)).Result; pair.Item1 = 1; return pair; }", true)]
    [InlineData("public object Get() { var pair = ((List<Id>?)null, 0); (pair.Item1, pair.Item2) = Task.FromResult((_items, 0)).Result; return pair; }", true)]
    [InlineData("public object Get() { var pair = ((List<Id>?)null, 0); (pair.Item1, pair.Item2) = new { Pair = (_items, 0) }.Pair; return pair; }", true)]
    [InlineData("public object Get() { var pair = (0, (object)1); (_, pair.Item2) = new { Pair = (0, (object)_items) }.Pair; return pair.Item2; }", true)]
    [InlineData("public object Get() { var pair = (0, (object)1); (_, pair.Item2) = new { Pair = (0, (object)2) }.Pair; return pair.Item2; }", false)]
    public Task Analyze_Should_Track_OpaqueTupleProperties(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Collection exposure follows tuple elements")]
    [InlineData("public (object Items, int Count) Get() => (_items, _items.Count);", true)]
    [InlineData("public (object Items, int Count) Get() => (_items.AsReadOnly(), _items.Count);", false)]
    [InlineData("public object Items => ((object)_items, 1).Item1;", true)]
    [InlineData("public object Items => new ValueTuple<object, int>(_items, 1).Item1;", true)]
    [InlineData("public object Items => new ValueTuple<object, object>(_items, 1).Item2;", false)]
    [InlineData("public object Items => new ValueTuple<object, int>(item2: 1, item1: _items).Item1;", true)]
    [InlineData("public object Items => new ValueTuple<object, int>(1, 0) { Item1 = _items }.Item1;", true)]
    [InlineData("public object Items => new ValueTuple<object, int>(_items, 0) { Item1 = 1 }.Item1;", false)]
    [InlineData("public (object, int) Items => new ValueTuple<object, int>(1, 0) { Item1 = _items };", true)]
    [InlineData("public (object, int) Items => new ValueTuple<object, int>(_items, 0) { Item1 = 1 };", false)]
    [InlineData("public (object, object) Items => new ValueTuple<object, object>(item2: _items, item1: _items) { Item1 = 1 };", true)]
    [InlineData("public (object, object) Items => new ValueTuple<object, object>(item2: _items, item1: _items) { Item2 = 2, Item1 = 1 };", false)]
    [InlineData("public object Items => new ValueTuple<ValueTuple<object, int>, int>(new(_items, 1), 2).Item1.Item1;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => new ValueTuple<IReadOnlyCollection<Id>, int>(_items.AsReadOnly(), 1).Item1;", false)]
    [InlineData("public (IReadOnlyCollection<Id>, int) Items => new ValueTuple<IReadOnlyCollection<Id>, int>(_items.AsReadOnly(), 1);", false)]
    [InlineData("public object Items => new Tuple<object>(_items).Item1;", true)]
    [InlineData("public object Items => new Tuple<object, object>(_items, 1).Item2;", false)]
    [InlineData("public object Items => new Tuple<Tuple<object>, int>(new(_items), 1).Item1.Item1;", true)]
    [InlineData("public object Items => Tuple.Create<object>(_items).Item1;", true)]
    [InlineData("public object Items => Tuple.Create<int, int, int, int, int, int, int, object>(1, 2, 3, 4, 5, 6, 7, _items).Rest.Item1;", true)]
    [InlineData("public object Items => Tuple.Create<object, object>(_items, 1).Item2;", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => new Tuple<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Item1;", false)]
    [InlineData("public Tuple<IReadOnlyCollection<Id>> Items => Tuple.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly());", false)]
    [InlineData("public object Items => ((object)_items, (object)1).Item2;", false)]
    [InlineData("public object Items => (item: (object)_items, count: 1).Item1;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 1).Item1;", false)]
    [InlineData("public IReadOnlyCollection<Id> Get((IReadOnlyCollection<Id>, int) pair) => pair.Item1;", true)]
    [InlineData("public object Get(Tuple<object> tuple) => tuple.Item1;", false)]
    [InlineData("public object Get() => new Tuple<int, int, int, int, int, int, int, Tuple<object>>(1, 2, 3, 4, 5, 6, 7, new Tuple<object>(_items)).Rest.Item1;", true)]
    [InlineData("public object Get() => new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>>(1, 2, 3, 4, 5, 6, 7, new ValueTuple<object>(_items)).Item8;", true)]
    [InlineData("public object Get(ValueTuple<object> rest) => new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>>(1, 2, 3, 4, 5, 6, 7, rest).Item8;", false)]
    [InlineData("public object Get() => (((object)_items, 0), 0).Item1.Item1;", true)]
    [InlineData("public object Get() => ReadTuple().Item1; private Tuple<object> ReadTuple() => new(1);", false)]
    [InlineData("public object Get() => new DerivedTuple().Item1; public sealed class DerivedTuple() : Tuple<object>(1);", false)]
    [InlineData("public object Get(Box<Tuple<object>> source) => source.Value.Item1;", false)]
    [InlineData("public object Get() => new Tuple<object, object>(2, _items).Item1;", false)]
    [InlineData("public object Get() => Tuple.Create<object, object>(2, _items).Item1;", false)]
    [InlineData("public object Get() => (new ValueTuple<object, int>(_items, 1) { Item2 = 2 }).Item1;", true)]
    [InlineData("public object Get(((object, int), int) pair) => pair.Item1.Item1;", false)]
    [InlineData("public object Get() => (((object, int))((object)_items, 1)).Item1;", true)]
    [InlineData("public object Get() => new ValueTuple<object, int, int, int, int, int, int, ValueTuple<object>>(_items, 2, 3, 4, 5, 6, 7, new ValueTuple<object>(1)) { Rest = new ValueTuple<object>(2) }.Item1;", true)]
    [InlineData("public Tuple<object> Get() => new(_items);", true)]
    [InlineData("public object Get() => (((long, object))new ValueTuple<int, object>(0, 1)).Item2;", false)]
    [InlineData("public object Get() => (((long, object))new ValueTuple<int, object>(0, _items)).Item2;", true)]
    [InlineData("public object Get() => (((object, int))(_items, 1)).Item1;", true)]
    [InlineData("public object Get() => ((((object, int), long))((_items, 0), 0)).Item1.Item1;", true)]
    [InlineData("public object Get() => (((long, object))new ValueTuple<int, object>(0, _items) { Item2 = 1 }).Item2;", false)]
    [InlineData("public object Get() => (((object, long))new ValueTuple<object, int>(1, 0) { Item1 = _items }).Item1;", true)]
    [InlineData("public ReadOnlyMemory<Id> Get() => (((ReadOnlyMemory<Id>, long))new ValueTuple<Id[], int>(new Id[1], 0)).Item1;", false)]
    [InlineData("public ReadOnlyMemory<object> Get() => (((ReadOnlyMemory<object>, long))new ValueTuple<object[], int>(new object[] { _items }, 0)).Item1;", true)]
    [InlineData("public object Get() => (((object, long))(((ReadOnlyMemory<Id>, long))new ValueTuple<Id[], int>(new Id[1], 0))).Item1;", false)]
    [InlineData("public object Get() => (((object, long))(((ReadOnlyMemory<object>, long))new ValueTuple<object[], int>(new object[] { _items }, 0))).Item1;", true)]
    [InlineData("public object Get() => (((object, int))new CustomTuple()).Item1; public sealed class CustomTuple { public static implicit operator (object, int)(CustomTuple value) => (1, 2); }", false)]
    [InlineData("public object Get() => (((object, int))(object)new ValueTuple<object, int>(1, 2)).Item1;", false)]
    [InlineData("public object Get(bool choose) => new object[] { choose ? (object)new ValueTuple<object, int>(_items, 1) : new object() }.OfType<ValueTuple<object, int>>().First();", true)]
    [InlineData("public ImmutableArray<(object, int)> Get(IEnumerable<object> values) => values.Append((_items, 1)).OfType<(object, int)>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(object, int)> Get(IEnumerable<object> values) => values.Append(new ValueTuple<object, int>(_items, 1)).OfType<(object, int)>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new ValueTuple<object, int>(_items, 1) }.Select(value => (object)value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<Tuple<object>> Get() => new object[] { _items }.Select(item => new Tuple<object>(item)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<Tuple<object>> Get() => new object[] { _items.AsReadOnly() }.Select(item => new Tuple<object>(item)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new object[] { _items }.Select(item => (0, item)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => new Tuple<object>(item)).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => new Tuple<object>(item)).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(outer => (object)new[] { 0 }.Select(inner => new Tuple<object>(outer)).ToImmutableArray()).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<CustomResult> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => (item, 0).Item1).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<Tuple<object>> Get() => new object[] { _items }.Select(item => Tuple.Create(1, 2, 3, 4, 5, 6, 7, item).Rest).OfType<Tuple<object>>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { ((object)_items, 0) }.Select(pair => pair.Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)_items) }.Select(pair => (object)pair.Item1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { ((object)_items, 0) }.Select(pair => pair.Item1).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { Tuple.Create((object)_items, 0) }.Select(pair => pair.Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { ((object)_items, 0) }.Select(pair => pair).Select(pair => pair.Item1).ToImmutableArray();", true)]
    public Task Analyze_Should_CheckCollectionProtection_When_UsingTuplePayloads(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
