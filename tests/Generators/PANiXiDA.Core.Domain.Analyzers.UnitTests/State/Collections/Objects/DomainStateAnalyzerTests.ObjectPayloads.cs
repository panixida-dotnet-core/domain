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

    [Theory(DisplayName = "Record properties follow explicit object and copy initializers")]
    [InlineData("new InitializedPayload { Value = _items }.Value", true)]
    [InlineData("new InitializedPayload { Value = _items.AsReadOnly() }.Value", false)]
    [InlineData("(new InitializedPayload() with { Value = _items }).Value", true)]
    [InlineData("(new InitializedPayload { Value = _items } with { Value = 1 }).Value", false)]
    [InlineData("(new InitializedPayload { Value = _items } with { Other = 1 }).Value", true)]
    [InlineData("new InitializedPayload().Value", false)]
    [InlineData("new InitializedPayload()[1]", false)]
    public Task Analyze_Should_ReadExplicitlyInitializedRecordProperties(string expression, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get() => {{expression}};

            public sealed record InitializedPayload
            {
                public object Value { get; init; } = null!;
                public int Other { get; init; }
                public object this[int index] => index;
            }
            """, reports);
    }

    [Theory(DisplayName = "Anonymous member reads inspect the selected receiver alternatives")]
    [InlineData("var payload = choose ? new { Value = (object)_items } : new { Value = (object)1 }; return payload.Value;", true)]
    [InlineData("var payload = choose ? new { Value = (object)_items.AsReadOnly() } : new { Value = (object)1 }; return payload.Value;", false)]
    [InlineData("var payload = false ? new { Value = (object)_items } : new { Value = (object)1 }; return payload.Value;", false)]
    [InlineData("var first = choose ? new { Value = (object)_items } : null; var payload = first ?? new { Value = (object)1 }; return payload.Value;", true)]
    [InlineData("var first = choose ? new { Value = (object)1 } : null; var payload = first ?? new { Value = (object)_items.AsReadOnly() }; return payload.Value;", false)]
    [InlineData("var payload = choose switch { true => new { Value = (object)_items }, false => new { Value = (object)1 } }; return payload.Value;", true)]
    [InlineData("var payload = choose ? new { Outer = new { Value = (object)_items } } : new { Outer = new { Value = (object)1 } }; return payload.Outer.Value;", true)]
    public Task Analyze_Should_FollowAnonymousPropertiesAcrossReceiverAlternatives(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose) { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Constructor arguments can expose collections through records from referenced assemblies")]
    [InlineData("new ReferencedPayload(_items)", true)]
    [InlineData("new ReferencedPayload(_items.AsReadOnly())", false)]
    [InlineData("new ReferencedPayload(1)", false)]
    [InlineData("new ReferencedScalar(1)", false)]
    [InlineData("new ReferencedTypedPayload(new List<object> { _items })", true)]
    [InlineData("new ReferencedPayload(_items).Value", true)]
    [InlineData("new ReferencedPayload(_items.AsReadOnly()).Value", false)]
    [InlineData("new ReferencedPayload(_items) { Value = 1 }.Value", false)]
    [InlineData("new ReferencedPayload(_items).Count", false)]
    [InlineData("new ReferencedPayload(_items).Token", false)]
    [InlineData("new ReferencedTypedPayload(new List<object> { _items }).Value", true)]
    public async Task Analyze_Should_CheckConstructorPayloadsOfRecordsFromMetadata(string expression, bool reports)
    {
        var external = CreateCompilation("""
            public sealed record ReferencedPayload(object Value)
            {
                public int Count => 1;
                public Guid Token => Guid.Empty;
            }
            public sealed record ReferencedScalar(int Value);
            public sealed record ReferencedTypedPayload
            {
                public ReferencedTypedPayload(List<object> source) => Value = source;
                public object Value { get; }
            }
            """, assemblyName: "RecordPayloads");
        using var stream = new MemoryStream();
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.True(external.Emit(stream, cancellationToken: cancellationToken).Success);

        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                private readonly List<Id> _items = [];
                public object Get() => {{expression}};
            }
            """).AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Fact(DisplayName = "Record copies reuse equivalent member replacements across alternatives")]
    public Task Analyze_Should_ReuseEquivalentRecordReplacements()
    {
        const int slotCount = 30;
        string members = string.Join(Environment.NewLine, Enumerable.Range(1, slotCount).Select(index =>
            $"public int Slot{index} {{ get; init; }}"));
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, slotCount).Select(index =>
            $"var payload{index} = choose ? payload{index - 1} with {{ Slot{index} = 1 }} : payload{index - 1} with {{ Slot{index} = 1 }};"));

        return CheckReturnedCollectionAsync($$"""
            private sealed record Payload
            {
                {{members}}
            }

            public object Get(bool choose)
            {
                var payload0 = new Payload();
                {{locals}}
                return payload{{slotCount}} with { };
            }
            """, reports: false);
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

    [Fact(DisplayName = "Record copies reuse analysis of shared local initializers")]
    public Task Analyze_Should_ReuseRecordCopyInitializers()
    {
        const int localCount = 30;
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"var payload{index} = choose ? payload{index - 1} : payload{index - 1};"));
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                var payload0 = new RecordBox(_items);
                {{locals}}
                return payload{{localCount}} with { Value = 1 };
            }
            """, reports: false);
    }

    [Theory(DisplayName = "Collection exposure follows values stored in object members")]
    [InlineData("public object Items => new Box<object> { Value = _items };", true)]
    [InlineData("public Box Items => new() { Value = _items };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) with { Value = _items };", true)]
    [InlineData("public RecordBox Items => new RecordBox(_items);", true)]
    [InlineData("public RecordBox Items => new RecordBox(_items.AsReadOnly());", false)]
    [InlineData("public RecordBox Items => new RecordBox(_items) { Value = 1 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(_items) with { Value = 1 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(_items) with { Other = 1 };", true)]
    [InlineData("public object Get() { var payload = new RecordBox(_items); return payload with { }; }", true)]
    [InlineData("public object Get() { var payload = new RecordBox(_items); var alias = payload; return alias with { Other = 1 }; }", true)]
    [InlineData("public object Get() { var payload = new RecordBox(_items); return payload with { Value = 1 }; }", false)]
    [InlineData("public object Get(bool choose) { var payload = new RecordBox(_items); var next = choose ? payload with { Value = 1 } : payload with { Other = 1 }; return next with { }; }", true)]
    [InlineData("public object Get() { var payload = new RecordBox(_items.AsReadOnly()); return payload with { }; }", false)]
    [InlineData("public object Get() { var payload = new RecordBox(_items); payload = new RecordBox(1); return payload with { }; }", false)]
    [InlineData("public RecordBox<object> Items => new RecordBox<object>(_items) { Value = 1 };", false)]
    [InlineData("public RecordBox<object> Items => new RecordBox<object>(0, _items);", true)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new(_items.AsReadOnly());", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new(_items);", true)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new(_items) { Value = _items.AsReadOnly() };", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new RecordBox<IReadOnlyCollection<Id>>(_items.AsReadOnly()) with { };", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new RecordBox<IReadOnlyCollection<Id>>(_items) with { Value = _items.AsReadOnly() };", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Get(RecordBox<IReadOnlyCollection<Id>> source) => source with { };", true)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Get(RecordBox<IReadOnlyCollection<Id>> source) => source with { Value = _items.AsReadOnly() };", false)]
    [InlineData("public object Items => new RecordBox<object>(_items).Value;", true)]
    [InlineData("public object Items => (new RecordBox<object>(_items) with { Value = 1 }).Value;", false)]
    [InlineData("public object Items => (new RecordBox<object>(1) with { Value = _items }).Value;", true)]
    [InlineData("public object Items => new RecordBox<RecordBox<object>>(new(_items)).Value.Value;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => new RecordBox<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Value;", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(RecordBox<IReadOnlyCollection<Id>> source) => source.Value;", true)]
    [InlineData("public RecordBox Items => new RecordBox(1, __arglist(_items));", false)]
    [InlineData("public RecordBox Items => new RecordBox(1) { Value = _items } with { };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) { Value = _items } with { Other = 2 };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) { Value = _items } with { Value = 2 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(1) { Field = _items } with { Field = 2 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(1) { [0] = _items } with { Other = 2 };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) with { Value = _items } with { Other = 2 };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) with { Value = _items } with { Value = 2 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(1) { Value = _items } with { Other = 2 } with { Value = 3 };", false)]
    [InlineData("public RecordBox Get(RecordBox source) => source with { Other = 1 };", false)]
    [InlineData("public RecordBox Get(bool flag) => (flag ? new RecordBox(1) : new RecordBox(1) { Value = _items }) with { };", true)]
    [InlineData("public RecordBox Get(bool flag) => (flag ? new RecordBox(1) { Value = _items } : new RecordBox(1)) with { };", true)]
    [InlineData("public RecordBox Get(RecordBox? source) => (source ?? new RecordBox(1) { Value = _items }) with { };", true)]
    [InlineData("public RecordBox Items => ((RecordBox?)new RecordBox(1) { Value = _items } ?? new RecordBox(1)) with { };", true)]
    [InlineData("public RecordBox Get(bool flag) => (flag switch { false => new RecordBox(1), _ => new RecordBox(1) { Value = _items } }) with { };", true)]
    [InlineData("public RecordBox Items => ((RecordBox)(object)new RecordBox(1) { Value = _items }) with { };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) with { Value = _items.AsReadOnly() };", false)]
    [InlineData("public RecordBox Items => new RecordBox(1) with { Hidden = _items };", false)]
    [InlineData("public RecordBox<object> Items => new RecordBox<object>(1) with { Value = _items };", true)]
    [InlineData("public RecordBox<List<Id>> Items => new RecordBox<List<Id>>(_items) with { };", true)]
    [InlineData("public Box Items => new() { Value = _items.AsReadOnly() };", false)]
    [InlineData("public Box Items => new() { Field = _items };", true)]
    [InlineData("public Box Items => new() { Hidden = _items };", false)]
    [InlineData("public Box Items => new() { WriteOnly = _items };", false)]
    [InlineData("public Box Items => new() { Values = { _items } };", true)]
    [InlineData("public Box Items => new() { Array = { [0] = _items } };", true)]
    [InlineData("public object Items => new Box<object> { Field = 1 };", false)]
    [InlineData("public object Items => new Box<Box<object>> { Value = new() { Value = _items } };", true)]
    [InlineData("public object Items => new Box<dynamic> { Value = _items };", true)]
    [InlineData("public object Items => (new { Value = (object)_items } with { Value = 1 }).Value;", false)]
    [InlineData("public object Items => (new { Value = (object)_items } with { }).Value;", true)]
    [InlineData("public object Items => new { Value = (object)_items } with { };", true)]
    [InlineData("public object Items => new { Value = (object)_items } with { Value = 1 };", false)]
    [InlineData("public object Get() => BoxItems(_items); private static Box<object> BoxItems(dynamic value) => new() { Value = value };", true)]
    [InlineData("public object Items => new Box<object>(1);", false)]
    [InlineData("public object Items => new Holder<Id>();", false)]
    [InlineData("public object Items => new Holder<object> { Values = { 1 } };", false)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } };", true)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } }.ConfigureAwait();", false)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } }.Add(1);", false)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } }.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(new Holder<object> { Values = { _items } }.ToArray());", false)]
    [InlineData("public object Items => new Holder<object>();", false)]
    [InlineData("public object Items => new Holder<Id>().Values;", true)]
    [InlineData("public object Get() => (new RecordBox(_items) { Value = 1 }).Value;", false)]
    [InlineData("public object Get() => (new RecordBox(_items) with { Value = 1 }).Value;", false)]
    [InlineData("public object Get() => new RecordBox<RecordBox>(new RecordBox(_items)).Value.Value;", true)]
    [InlineData("public RecordBoxWithField<IReadOnlyCollection<Id>> Get() => new(_items.AsReadOnly()); public sealed record RecordBoxWithField<T>(T Value) { public readonly IReadOnlyCollection<Id> Items = new List<Id>(); }", true)]
    [InlineData("public Box<object> Get(bool select) => CollectionPayload.Capture(select ? new object[] { 1 } : new object[] { _items });", true)]
    [InlineData("public Box<object> Get(bool select) => CollectionPayload.Capture(select ? new object[] { _items } : Array.Empty<object>());", true)]
    [InlineData("public Box<object> Get(object[]? first) => CollectionPayload.Capture(first ?? new object[] { _items });", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items } ?? Array.Empty<object>());", true)]
    [InlineData("public Box<object> Get(bool select) => CollectionPayload.Capture(select switch { true => new object[] { 1 }, _ => new object[] { _items } });", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture<object>([1, ..new object[] { _items }]);", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new List<object>(new object[] { _items }));", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items }.ToList());", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureView<object>(new Holder<object>().Span);", false)]
    [InlineData("public object Get() => new DerivedRecord().Value; public record BaseRecord(object Value); public sealed record DerivedRecord() : BaseRecord(1);", false)]
    [InlineData("public object Get() => new RecordBox(_items) { Other = 1 }.Value;", true)]
    [InlineData("public object Get() => (new RecordBox(_items) with { Other = 1 }).Value;", true)]
    [InlineData("public object Get(Box<RecordBox> holder) => holder.Value.Value;", false)]
    [InlineData("public object Get() => new Box<object>()[0]; public sealed class Box<T> { public object this[int index] => index; }", false)]
    [InlineData("public object Get() => new Box<object, object>()[0]; public sealed class Box<T, U> { public object this[int index] => index; }", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture<object>(ImmutableArray.Create<object>(_items));", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture<object>(new List<object>(capacity: 1));", false)]
    [InlineData("public object Get() => new RecordBox(_items) { Field = 0 }.Value;", true)]
    [InlineData("public object Get() => new RecordBox<object>(1, _items).Value;", false)]
    [InlineData("public object Get() => new Holder<object>().Span[0];", false)]
    [InlineData("public RecordBox<List<Id>> Get() => new(_items);", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(Enumerable.Repeat<object>(_items, 2));", true)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox(Value);", true)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object? Value) : BaseBox(Value ?? new object());", true)]
    [InlineData("public DerivedBox Get() => new(_items.AsReadOnly()); public record BaseBox(object Value); public sealed record DerivedBox(object? Value) : BaseBox(Value ?? new object());", false)]
    [InlineData("public DerivedBox Get(bool flag) => new(_items, flag); public record BaseBox(object Value); public sealed record DerivedBox(object Value, bool Keep) : BaseBox(Keep ? Value : new object());", true)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox(false ? Value : new object());", false)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox(true ? Value : new object());", true)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox((object?)null ?? Value);", true)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox((object?)\"replacement\" ?? Value);", false)]
    [InlineData("public DerivedBox Get(bool flag) => new(_items, flag); public record BaseBox(object Value); public sealed record DerivedBox(object Value, bool Keep) : BaseBox(Keep switch { true => Value, false => new object() });", true)]
    [InlineData("public object Get(bool flag) => new DerivedBox(1, _items, flag) { Other = 1 }.Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Other, bool Keep) : BaseBox(Keep ? Value : Other);", true)]
    [InlineData("public object Get() => new DerivedBox(1, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object? Value, object Fallback) : BaseBox(Value ?? Fallback);", false)]
    [InlineData("public object Get() => new DerivedBox(1, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Fallback) : BaseBox(Value as string ?? Fallback);", true)]
    [InlineData("public object Get() => new DerivedBox(\"known\", _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Fallback) : BaseBox(Value as string ?? Fallback);", false)]
    [InlineData("public object Get() => new DerivedBox(null, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object? Value, object Fallback) : BaseBox(Value as string ?? Fallback);", true)]
    [InlineData("public object Get(object value) => new DerivedBox(value, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Fallback) : BaseBox(Value as string ?? Fallback);", true)]
    [InlineData("public object Get() => new DerivedBox(_items, 0).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Fallback) : BaseBox(Value as List<Id> ?? Fallback);", true)]
    [InlineData("public object? Get() => new DerivedBox(1).Value; public record BaseBox(object? Value); public sealed record DerivedBox(object? Value) : BaseBox(Value as List<Id>);", false)]
    [InlineData("public object Get() => new DerivedBox(1, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Fallback) : BaseBox(Value as int? ?? Fallback);", false)]
    [InlineData("public object Get() => new DerivedBox(1, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, object Fallback) : BaseBox(Value as long? ?? Fallback);", true)]
    [InlineData("public object Get() => new DerivedBox(null, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object? Value, object Fallback) : BaseBox(Value ?? Fallback);", true)]
    [InlineData("public object Get(object? value) => new DerivedBox(value, _items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object? Value, object Fallback) : BaseBox(Value ?? Fallback);", true)]
    [InlineData("public object Get() => new DerivedBox(_items, false).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, bool Keep) : BaseBox(Keep ? Value : 0);", false)]
    [InlineData("public object Get() => new DerivedBox(_items, true).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value, bool Keep) : BaseBox(Keep ? Value : 0);", true)]
    [InlineData("public DerivedBox Get() => new(_items.AsReadOnly()); public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox(Value);", false)]
    [InlineData("public DerivedBox Get() => new(_items) { Value = 1 }; public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox(Value);", false)]
    [InlineData("public DerivedBox Get() => new(_items) { Argument = 1 }; public record BaseBox(object Value); public sealed record DerivedBox(object Argument) : BaseBox(Argument);", true)]
    [InlineData("public object Get() => new DerivedBox(_items).Value; public record BaseBox(object Value); public sealed record DerivedBox(object Value) : BaseBox(Value);", true)]
    [InlineData("public object Get(object value) => ((RecordBox)value).Value;", false)]
    [InlineData("public object Get() => Current.Value; private static RecordBox Current => new(1);", false)]
    [InlineData("public GenericDerived<object> Get() => new(_items); public record GenericBase<T>(T Value); public sealed record GenericDerived<T>(T Value) : GenericBase<T>(Value);", true)]
    [InlineData("public DerivedBox Get() => new(_items, 1); public record BaseBox(object First, object Second); public sealed record DerivedBox(object First, object Second) : BaseBox(First, Second);", true)]
    [InlineData("public DerivedBox Get() => new(_items); public record BaseBox(object Value); public sealed record DerivedBox(object Argument) : BaseBox(1);", true)]
    [InlineData("public DerivedBox Get() => new(_items); public sealed record DerivedBox(object Value) : IDisposable { public void Dispose() { } }", true)]
    public Task Analyze_Should_CheckCollectionProtection_When_UsingObjectPayloads(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
