namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Dictionary views preserve the keys or values of stable local receivers")]
    [InlineData("var map = new Dictionary<int, object> { [0] = _items }; return map.Values.ToImmutableArray();", true)]
    [InlineData("var map = new Dictionary<int, object> { [0] = _items.AsReadOnly() }; return map.Values.ToImmutableArray();", false)]
    [InlineData("var map = new Dictionary<object, int> { [_items] = 0 }; return map.Keys.ToImmutableArray();", true)]
    [InlineData("var map = new Dictionary<int, object> { [0] = 1 }; map[0] = _items; return map.Values.ToImmutableArray();", true)]
    [InlineData("var map = new Dictionary<int, object> { [0] = Guid.Empty }; map[1] = _items; return map.Values.OfType<Guid>().ToImmutableArray();", false)]
    [InlineData("var map = new Dictionary<int, object> { [0] = 1 }; map[1] = _items; return map.Values.OfType<object>().ToImmutableArray();", true)]
    [InlineData("var map = new Dictionary<object, int> { [0] = 1 }; map[_items] = 2; return map.Values.ToImmutableArray();", false)]
    [InlineData("var map = new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items); return map.Values.ToImmutableArray();", true)]
    [InlineData("var map = new Dictionary<int, object> { [0] = 1 }; _ = map.ContainsKey(0); return map.Values.ToImmutableArray();", false)]
    [InlineData("var map = new Dictionary<int, object> { [0] = _items.AsReadOnly() }; _ = map.TryGetValue(0, out _); return map.Values.ToImmutableArray();", false)]
    [InlineData("var map = new Dictionary<int, object> { [0] = _items.AsReadOnly() }; _ = map.ContainsValue(1); return map.Values.ToImmutableArray();", false)]
    public Task Analyze_Should_CheckViewsOfLocalDictionaryReceivers(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($"public object Get() {{ {body} }}", reports);
    }

    [Theory(DisplayName = "Dictionary views follow known object members and retain the declared-type fallback")]
    [InlineData("return new { Map = new Dictionary<int, object> { [0] = _items } }.Map.Values.ToImmutableArray();", true)]
    [InlineData("return new { Map = new Dictionary<int, object> { [0] = _items.AsReadOnly() } }.Map.Values.ToImmutableArray();", false)]
    [InlineData("return new { Map = new Dictionary<object, int> { [_items] = 0 } }.Map.Keys.ToImmutableArray();", true)]
    [InlineData("return new { Map = new Dictionary<int, object> { [0] = _items, [1] = 1 } }.Map.Values.OfType<int>().ToImmutableArray();", false)]
    [InlineData("var box = choose ? new TypedMap(new() { [0] = _items.AsReadOnly() }) : unknown; return box.Map.Values.ToImmutableArray();", true)]
    [InlineData("var box = choose ? new TypedMap(new() { [0] = _items.AsReadOnly() }) : new TypedMap(new()); return box.Map.Values.ToImmutableArray();", false)]
    [InlineData("var box = choose ? new { Map = new Dictionary<int, object> { [0] = _items } } : new { Map = opaque }; return box.Map.Values.ToImmutableArray();", true)]
    [InlineData("return new { Map = opaque }.Map.Values.ToImmutableArray();", false)]
    [InlineData("return new DictionaryHolder().Map.Values.ToImmutableArray();", false)]
    [InlineData("var map = new Dictionary<int, object> { [0] = 1 }; map[0] = _items; return new { Map = map }.Map.Values.ToImmutableArray();", true)]
    [InlineData("return new { Map = new[] { 0 }.ToFrozenDictionary(i => i, _ => (object)_items) }.Map.Values.ToImmutableArray();", true)]
    public Task Analyze_Should_CheckViewsOfDictionaryMembers(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, TypedMap unknown, Dictionary<int, object> opaque) { {{body}} }
            public sealed record TypedMap(Dictionary<int, IReadOnlyCollection<Id>> Map);
            private sealed class DictionaryHolder { public Dictionary<int, object> Map { get; } = new(); }
            """, reports);
    }

    [Theory(DisplayName = "Dictionary views preserve payloads and analysis bindings from tuple fields")]
    [InlineData("public object Get() => (new Dictionary<int, object> { [0] = _items }, 0).Item1.Values.ToImmutableArray();", true)]
    [InlineData("public object Get() => (new Dictionary<int, object> { [0] = _items.AsReadOnly() }, 0).Item1.Values.ToImmutableArray();", false)]
    [InlineData("public object Get() => (Map: new Dictionary<object, int> { [_items] = 0 }, 0).Map.Keys.ToImmutableArray();", true)]
    [InlineData("public object Get() => (new Dictionary<int, object> { [0] = _items, [1] = 1 }, 0).Item1.Values.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public object Get() => (new Dictionary<int, object> { [0] = _items }, 0).Item1.Values.Select(value => value).ToImmutableArray();", true)]
    [InlineData("public object Get((Dictionary<int, object> Map, int Other) unknown) => unknown.Map.Values.ToImmutableArray();", false)]
    [InlineData("public object Get(bool choose, (Dictionary<int, IReadOnlyCollection<Id>> Map, int Other) unknown) => (choose ? (Map: new Dictionary<int, IReadOnlyCollection<Id>> { [0] = _items.AsReadOnly() }, Other: 0) : unknown).Map.Values.ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => (Map: new Dictionary<int, object> { [0] = value }, 0)).SelectMany(tuple => tuple.Map.Values).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items.AsReadOnly() }.Select(value => (Map: new Dictionary<int, object> { [0] = value }, 0)).SelectMany(tuple => tuple.Map.Values).ToImmutableArray();", false)]
    public Task Analyze_Should_CheckViewsOfDictionaryTupleFields(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Fact(DisplayName = "A Values property on a custom collection retains its declared element fallback")]
    public Task Analyze_Should_KeepFallbackForNonDictionaryViews()
    {
        return CheckReturnedCollectionAsync("""
            public object Get()
            {
                var items = new CustomCollection { 1 };
                items.Add(_items);
                return items.Values.ToImmutableArray();
            }

            private sealed class CustomCollection : List<object>
            {
                public IEnumerable<object> Values => this;
            }
            """, reports: false);
    }

    [Theory(DisplayName = "Dictionary lookups preserve values from stable local receivers")]
    [InlineData("public object Get() { var values = new Dictionary<int, object> { { 0, _items } }; return values[0]; }", true)]
    [InlineData("public object Get() { var values = new Dictionary<int, object> { [0] = _items, [1] = 1 }; return values[1]; }", false)]
    [InlineData("public object Get() { var values = new Dictionary<int, object> { [0] = _items.AsReadOnly() }; var alias = values; return alias[0]; }", false)]
    [InlineData("public object Get() { var values = new Dictionary<int, object> { [0] = 1 }; values[0] = _items; return values[0]; }", true)]
    [InlineData("public int Get() { var values = new Dictionary<object, int> { [0] = 1 }; values[0] = 2; return values[0]; }", false)]
    [InlineData("public object Get(bool choose) { var values = choose ? new Dictionary<int, object> { [0] = _items } : new Dictionary<int, object> { [0] = 1 }; return values[0]; }", true)]
    [InlineData("public object Get() => Task.FromResult(new Dictionary<int, object> { [0] = _items, [1] = 1 }).Result[0];", true)]
    [InlineData("public object Get() => Task.FromResult(new Dictionary<int, object> { [0] = _items, [1] = 1 }).Result[1];", false)]
    public Task Analyze_Should_FollowLocalDictionaryLookupReceivers(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }

    [Theory(DisplayName = "Unresolved dictionary pairs preserve collection-bearing value types")]
    [InlineData("List<Id>?", "null", "_items", true)]
    [InlineData("IReadOnlyCollection<Id>?", "null", "_items", true)]
    [InlineData("int", "1", "0", false)]
    public Task Analyze_Should_RetainTypedValuesWhenPairsCannotBeReconstructed(string type, string safe, string value, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object? Get() => new[] { ReadPair(), KeyValuePair.Create<int, {{type}}>(1, {{safe}}) }.ToImmutableDictionary()[0];
            private KeyValuePair<int, {{type}}> ReadPair() => new(0, {{value}});
            """, reports);
    }

    [Theory(DisplayName = "Dictionary copies keep the key and value of each possible pair")]
    [InlineData("(choose ? KeyValuePair.Create(0, (object)_items) : KeyValuePair.Create(0, (object)1))", 0, true)]
    [InlineData("(choose ? KeyValuePair.Create(0, (object)_items) : KeyValuePair.Create(0, (object)1))", 1, false)]
    [InlineData("(choose ? KeyValuePair.Create(0, (object)1) : KeyValuePair.Create(0, (object)_items))", 0, true)]
    [InlineData("(false ? KeyValuePair.Create(0, (object)_items) : KeyValuePair.Create(0, (object)1))", 0, false)]
    [InlineData("(choose switch { true => KeyValuePair.Create(2, (object)1), false => KeyValuePair.Create(0, (object)_items) })", 0, true)]
    [InlineData("(choose switch { true => KeyValuePair.Create(2, (object)1), false => KeyValuePair.Create(0, (object)_items) })", 2, false)]
    [InlineData("((KeyValuePair<int, object>?)null ?? KeyValuePair.Create(0, (object)_items))", 0, true)]
    public Task Analyze_Should_RetainDictionaryPairAlternatives(string pair, int lookup, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose) => new[] { {{pair}}, KeyValuePair.Create(1, (object)1) }.ToImmutableDictionary()[{{lookup}}];
            """, reports);
    }

    [Fact(DisplayName = "Dictionary copies reuse shared pair alternatives")]
    public Task Analyze_Should_ReuseDictionaryPairAlternatives()
    {
        const int localCount = 30;
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"var pair{index} = choose ? pair{index - 1} : pair{index - 1};"));

        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                var pair0 = KeyValuePair.Create(0, (object)_items);
                {{locals}}
                return new[] { pair{{localCount}}, KeyValuePair.Create(1, (object)1) }.ToImmutableDictionary()[0];
            }
            """, reports: true);
    }

    [Theory(DisplayName = "Dictionary replacement accounts for the equality of erased stable locals")]
    [InlineData("object value = new EqualList();", true)]
    [InlineData("object value = new List<Id>();", false)]
    [InlineData("object initial = new EqualList(); object value = initial;", true)]
    [InlineData("object value = choose ? new EqualList() : 1;", true)]
    [InlineData("object value = choose ? new List<Id>() : 1;", false)]
    [InlineData("object value = false ? new EqualList() : new List<Id>();", false)]
    public Task Analyze_Should_CheckDictionaryValueEqualityThroughStableLocals(string initializer, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                {{initializer}}
                return ImmutableDictionary<int, object>.Empty.Add(0, value).SetItem(0, 1)[0];
            }
            """ + EqualListDeclaration, reports);
    }

    [Fact(DisplayName = "Dictionary replacement reuses equality analysis of shared local choices")]
    public Task Analyze_Should_ReuseDictionaryValueEqualityInitializers()
    {
        const int localCount = 30;
        string locals = string.Join(Environment.NewLine, Enumerable.Range(1, localCount).Select(index =>
            $"object value{index} = choose ? value{index - 1} : value{index - 1};"));

        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose)
            {
                object value0 = new List<Id>();
                {{locals}}
                return ImmutableDictionary<int, object>.Empty.Add(0, value{{localCount}}).SetItem(0, 1)[0];
            }
            """, reports: false);
    }

    [Theory(DisplayName = "Key-value pair reads follow stable local initializers")]
    [InlineData("var pair = new KeyValuePair<int, object>(0, _items); return pair.Value;", true)]
    [InlineData("var pair = KeyValuePair.Create((object)_items, 0); var alias = pair; return alias.Key;", true)]
    [InlineData("var pair = KeyValuePair.Create(0, (object)_items.AsReadOnly()); return pair.Value;", false)]
    [InlineData("KeyValuePair<int, object>? pair = KeyValuePair.Create(0, (object)_items); return pair.Value.Value;", true)]
    [InlineData("var pair = KeyValuePair.Create(0, (object)_items); pair = KeyValuePair.Create(0, (object)1); return pair.Value;", false)]
    public Task Analyze_Should_FollowKeyValuePairLocals(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get() { {{body}} }
            """, reports);
    }

    [Theory(DisplayName = "Key-value pair member reads preserve the selected receiver alternatives")]
    [InlineData("var pair = choose ? new KeyValuePair<int, object>(0, _items) : new KeyValuePair<int, object>(0, 1); return pair.Value;", true)]
    [InlineData("var pair = choose ? KeyValuePair.Create(0, (object)_items.AsReadOnly()) : KeyValuePair.Create(0, (object)1); return pair.Value;", false)]
    [InlineData("var pair = false ? KeyValuePair.Create(0, (object)_items) : KeyValuePair.Create(0, (object)1); return pair.Value;", false)]
    [InlineData("var pair = candidate ?? KeyValuePair.Create(0, (object)_items); return pair.Value;", true)]
    [InlineData("KeyValuePair<int, object>? pair = choose ? KeyValuePair.Create(0, (object)_items) : KeyValuePair.Create(0, (object)1); return pair.Value.Value;", true)]
    [InlineData("var pair = choose switch { true => KeyValuePair.Create((object)_items, 0), false => KeyValuePair.Create((object)1, 0) }; return pair.Key;", true)]
    [InlineData("var pair = choose ? KeyValuePair.Create(0, KeyValuePair.Create(0, (object)_items)) : KeyValuePair.Create(0, KeyValuePair.Create(0, (object)1)); return pair.Value.Value;", true)]
    [InlineData("var pair = choose ? new RecordBox<KeyValuePair<int, object>>(KeyValuePair.Create(0, (object)_items)) : new RecordBox<KeyValuePair<int, object>>(KeyValuePair.Create(0, (object)1)); return pair.Value.Value;", true)]
    public Task Analyze_Should_FollowPairMembersAcrossReceiverAlternatives(string body, bool reports)
    {
        return CheckReturnedCollectionAsync($$"""
            public object Get(bool choose, KeyValuePair<int, object>? candidate) { {{body}} }
            """, reports);
    }
}
