using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Task results follow known object members and their alternatives")]
    [InlineData("new { Pending = Task.FromResult<object>(_items) }.Pending.Result", true)]
    [InlineData("new { Pending = Task.FromResult<object>(_items.AsReadOnly()) }.Pending.Result", false)]
    [InlineData("new Deferred(Task.FromResult<object>(_items)).Pending.GetAwaiter().GetResult()", true)]
    [InlineData("(choose ? unknown : new Deferred(Task.FromResult<object>(_items))).Pending.Result", true)]
    [InlineData("(choose ? unknown : new Deferred(Task.FromResult<object>(1))).Pending.Result", false)]
    [InlineData("new { Pending = Task.FromResult(new object[] { _items }) }.Pending.Result.ToImmutableArray()", true)]
    public Task Analyze_Should_FollowTaskResultsFromKnownObjectMembers(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, Deferred unknown) => {{expression}};

            public sealed record Deferred(Task<object> Pending);
            """, reports);
    }

    [Theory(DisplayName = "Object member reads follow records stored in selected tuple fields")]
    [InlineData("public object Get() => (new RecordBox(_items), 0).Item1.Value;", true)]
    [InlineData("public object Get() => (new RecordBox(_items.AsReadOnly()), 0).Item1.Value;", false)]
    [InlineData("public object Get() { var pair = (new RecordBox(1), new RecordBox(_items)); return pair.Item1.Value; }", false)]
    [InlineData("public object Get() { var pair = (new RecordBox(1), new RecordBox(_items)); return pair.Item2.Value; }", true)]
    [InlineData("public object Get(bool choose) => (choose ? (new RecordBox(1), 0) : (new RecordBox(_items), 1)).Item1.Value;", true)]
    [InlineData("public object Get((RecordBox, int) input) => input.Item1.Value;", false)]
    [InlineData("public object Get(bool choose, Task<(RecordBox, int)> input) => (choose ? input : Task.FromResult((new RecordBox(_items), 0))).Result.Item1.Value;", true)]
    public Task Analyze_Should_ReadObjectMembersFromSelectedTupleFields(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Indexed dictionaries follow the values of known object members")]
    [InlineData("new Payload(new Dictionary<int, object> { [0] = _items }).Items[0]", true)]
    [InlineData("new { Items = new Dictionary<int, object> { [0] = _items } }.Items[0]", true)]
    [InlineData("(choose ? input : new Payload(new Dictionary<int, object> { [0] = _items, [1] = 1 })).Items[1]", false)]
    [InlineData("(choose ? input : new Payload(new Dictionary<int, object> { [0] = 1, [1] = _items })).Items[1]", true)]
    [InlineData("unknown.Items[0]", true)]
    public Task Analyze_Should_SelectIndexedDictionaryValueFromKnownMembers(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, Payload input, TypedPayload unknown) => {{expression}};

            public sealed record Payload(Dictionary<int, object> Items);
            public sealed record TypedPayload(Dictionary<int, List<Id>> Items);
            """, reports);
    }

    [Theory(DisplayName = "Indexed lists check only selected elements of known object members")]
    [InlineData("new Payload(new List<object> { _items, 1 }).Items[1]", false)]
    [InlineData("(choose ? input : new Payload(new List<object> { _items, 1 })).Items[1]", false)]
    [InlineData("new { Items = new List<object> { 1, _items } }.Items[1]", true)]
    public Task Analyze_Should_SelectIndexedListElementFromKnownMembers(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, Payload input) => {{expression}};

            public sealed record Payload(List<object> Items);
            """, reports);
    }

    [Theory(DisplayName = "Indexed arrays follow the elements of known object members")]
    [InlineData("new Payload(new object[] { _items }).Values[0]", true)]
    [InlineData("new { Values = new object[] { 1, _items } }.Values[1]", true)]
    [InlineData("new Payload(new object[] { 1, _items }).Values[0]", false)]
    [InlineData("(choose ? input : new Payload(new object[] { _items })).Values[0]", true)]
    [InlineData("(choose ? input : new Payload(new object[] { _items, 1 })).Values[1]", false)]
    [InlineData("unknown.Values[0]", true)]
    [InlineData("OpaqueValues[0]", false)]
    public Task Analyze_Should_SelectIndexedElementFromKnownMembers(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, Payload input, TypedPayload unknown) => {{expression}};

            private object[] OpaqueValues => [1];

            public sealed record Payload(object[] Values);
            public sealed record TypedPayload(List<Id>[] Values);
            """, reports);
    }

    [Theory(DisplayName = "Collection copies inspect elements of known object members")]
    [InlineData("new Payload(new object[] { _items }).Values", true)]
    [InlineData("new { Values = new object[] { _items } }.Values", true)]
    [InlineData("new Payload(new object[] { _items.AsReadOnly() }).Values", false)]
    [InlineData("(choose ? input : new Payload(new object[] { _items })).Values", true)]
    [InlineData("(choose ? input : new Payload(new object[] { 1 })).Values", false)]
    [InlineData("new Payload(new object[] { _items }).Values.OfType<object>()", true)]
    [InlineData("new Payload(new object[] { _items }).Values.OfType<CustomResult>()", false)]
    public Task Analyze_Should_InspectElementsWhenCopyingObjectMembers(string source, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, Payload input) => {{source}}.ToImmutableArray();

            public sealed record Payload(object[] Values);
            """, reports);
    }

    [Theory(DisplayName = "Collection copies preserve declared element checks for unknown record members")]
    [InlineData("input.Values", true)]
    [InlineData("input.Values.OfType<List<Id>>()", true)]
    [InlineData("input.Values.OfType<CustomResult>()", false)]
    public Task Analyze_Should_CheckDeclaredElementsWhenCopyingUnknownMember(string source, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(Payload input) => {{source}}.ToImmutableArray();

            public sealed record Payload(List<Id>[] Values);
            """, reports);
    }

    [Theory(DisplayName = "Object member reads inspect known task results")]
    [InlineData("public object Get() => Task.FromResult(new RecordBox(_items)).Result.Value;", true)]
    [InlineData("public object Get() { var task = Task.FromResult(new RecordBox(_items.AsReadOnly())); return task.Result.Value; }", false)]
    [InlineData("public async Task<object> Get() => (await Task.FromResult(new RecordBox(_items))).Value;", true)]
    [InlineData("public object Get() => new ValueTask<KeyValuePair<int, object>>(KeyValuePair.Create(0, (object)_items)).Result.Value;", true)]
    [InlineData("public object Get() => Task.FromResult(Tuple.Create<object>(_items)).GetAwaiter().GetResult().Item1;", true)]
    [InlineData("public object Get(Task<RecordBox> pending) => pending.Result.Value;", false)]
    public Task Analyze_Should_ReadObjectMembersFromKnownTaskResults(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Positional record reads follow stable local initializers")]
    [InlineData("var payload = new RecordBox(_items); return payload.Value;", true)]
    [InlineData("var payload = new RecordBox(_items.AsReadOnly()); return payload.Value;", false)]
    [InlineData("var payload = new RecordBox(_items); var alias = payload; return alias.Value;", true)]
    [InlineData("var payload = new RecordBox<RecordBox>(new RecordBox(_items)); return payload.Value.Value;", true)]
    [InlineData("var payload = new RecordBox(_items); payload = new RecordBox(1); return payload.Value;", false)]
    public Task Analyze_Should_FollowPositionalPropertiesOfLocalRecords(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get() { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Positional record reads preserve the selected alternatives")]
    [InlineData("choose ? new RecordBox(_items) : new RecordBox(1)", true)]
    [InlineData("choose ? new RecordBox(_items.AsReadOnly()) : new RecordBox(1)", false)]
    [InlineData("false ? new RecordBox(_items) : new RecordBox(1)", false)]
    [InlineData("candidate ?? new RecordBox(_items)", true)]
    [InlineData("candidate ?? new RecordBox(_items.AsReadOnly())", false)]
    [InlineData("choose switch { true => new RecordBox(_items), false => new RecordBox(1) }", true)]
    [InlineData("choose switch { true => new RecordBox(_items.AsReadOnly()), false => new RecordBox(1) }", false)]
    public Task Analyze_Should_FollowPositionalPropertiesAcrossRecordAlternatives(string value, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, RecordBox? candidate)
            {
                var payload = {{value}};
                return payload.Value;
            }
            """, reports);
    }

    [Theory(DisplayName = "An opaque alternative retains the declared collection risk of a record member")]
    [InlineData("return payload.Value;", true)]
    [InlineData("return new object[] { payload.Value }.OfType<object>().ToImmutableArray();", true)]
    [InlineData("return new object[] { payload.Value }.OfType<string>().ToImmutableArray();", false)]
    public Task Analyze_Should_RetainUnknownPositionalRecordMemberAlternatives(string statement, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(RecordBox<IReadOnlyCollection<Id>>? candidate)
            {
                var payload = candidate ?? new RecordBox<IReadOnlyCollection<Id>>(_items.AsReadOnly());
                {{statement}}
            }
            """, reports);
    }

    [Theory(DisplayName = "Opaque record alternatives preserve risk through nested reads and type filters")]
    [InlineData("public IReadOnlyCollection<Id> Get(RecordBox<RecordBox<IReadOnlyCollection<Id>>>? candidate) { var payload = candidate ?? new RecordBox<RecordBox<IReadOnlyCollection<Id>>>(new(_items.AsReadOnly())); return payload.Value.Value; }", true)]
    [InlineData("public ImmutableArray<object> Get(RecordBox? candidate) { var payload = candidate ?? new RecordBox(1); return new object[] { payload.Value }.OfType<object>().ToImmutableArray(); }", false)]
    public Task Analyze_Should_ApplyDeclaredTypesToOpaqueRecordMembers(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Fact(DisplayName = "Positional record reads reuse shared alternatives")]
    public Task Analyze_Should_ReusePositionalRecordMemberAlternatives()
    {
        const int localCount = 30;
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"var payload{index} = choose ? payload{index - 1} with {{ Other = 1 }} : payload{index - 1} with {{ Other = 2 }};"));
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                var payload0 = new RecordBox(_items);
                {{locals}}
                return payload{{localCount}}.Value;
            }
            """, reports: true);
    }
}
