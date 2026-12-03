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

    [Theory(DisplayName = "Dictionary exposure follows the entries that reach the result")]
    [InlineData("public object Items => new Dictionary<Id, Id>().AsReadOnly();", false)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object>(new[] { new KeyValuePair<object, object>(_items, 1) }));", true)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object> { [_items] = 1 });", true)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object> { [1] = _items });", true)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object> { [1] = 2 });", false)]
    [InlineData("public object Items => new Dictionary<int, object> { [0] = _items }[0];", true)]
    [InlineData("public object Items => new Dictionary<int, object> { [0] = _items, [1] = 1 }[1];", false)]
    [InlineData("public object Get(int key) => new Dictionary<int, object> { [0] = _items, [1] = 1 }[key];", true)]
    [InlineData("public object Items => new Dictionary<int, object> { { 0, _items } }[0];", true)]
    [InlineData("public object Items => new Dictionary<int, object> { [0] = _items, [0] = 1 }[0];", false)]
    [InlineData("public object Items => new Dictionary<object, object> { [_items] = 1 }[_items];", false)]
    [InlineData("public object Items => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"key\"] = _items }[\"KEY\"];", true)]
    [InlineData("public object Items => new ReadOnlyDictionary<int, object>(new Dictionary<int, object> { [0] = _items })[0];", true)]
    [InlineData("public object Items => ImmutableDictionary<string, object>.Empty.Add(\"key\", _items)[\"key\"];", true)]
    [InlineData("public object Items => ImmutableDictionary<string, object>.Empty.Add(\"key\", _items).SetItem(\"key\", 1)[\"key\"];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).WithComparers(EqualityComparer<int>.Default)[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Remove(1)[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Remove(0)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, 1).RemoveRange(new[] { 0 })[1];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).RemoveRange(new[] { 1, 2 })[0];", true)]
    [InlineData("public object Get(IEnumerable<int> keys) => ImmutableDictionary<int, object>.Empty.Add(0, _items).RemoveRange(keys)[0];", true)]
    [InlineData("public object Get() => ImmutableSortedDictionary<int, object>.Empty.Add(0, _items).Remove(1)[0];", true)]
    [InlineData("public object Get(ImmutableDictionary<int, object> values) => values.Remove(1)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(key, _items).Remove(1)[0];", true)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>?)new KeyValuePair<int, object>(0, _items)).Value.Value;", true)]
    [InlineData("public object Get() => KeyValuePair.Create(0, KeyValuePair.Create(0, (object)_items)).Value.Value;", true)]
    [InlineData("public object Get() => KeyValuePair.Create(KeyValuePair.Create(0, (object)_items), 0).Key.Value;", true)]
    [InlineData("public object Get() => KeyValuePair.Create(0, KeyValuePair.Create((object)_items, 0)).Value.Key;", true)]
    [InlineData("public object Get() => KeyValuePair.Create(0, KeyValuePair.Create(0, (object)_items.AsReadOnly())).Value.Value;", false)]
    [InlineData("public object Get() => KeyValuePair.Create(0, (KeyValuePair<int, object>?)KeyValuePair.Create(0, (object)_items)).Value.Value.Value;", true)]
    [InlineData("public object Get(KeyValuePair<int, KeyValuePair<int, object>> pair) => pair.Value.Value;", false)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>?)KeyValuePair.Create(0, (object)_items.AsReadOnly())).Value.Value;", false)]
    [InlineData("public object Get(KeyValuePair<int, object>? value) => value.Value.Value;", false)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>?)null).Value.Value;", false)]
    [InlineData("public object Get() => new PairHolder().Value.Value; private sealed class PairHolder { public KeyValuePair<int, object> Value => new(0, 1); }", false)]
    [InlineData("public object Get() => new PairHolder().Pair.Value; private sealed class PairHolder { public KeyValuePair<int, object> Pair => new(0, 1); }", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).WithComparers(EqualityComparer<int>.Default)[1];", false)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.Add(0, _items).WithComparers(comparer)[1];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItem(0, 1).WithComparers(comparer)[0];", false)]
    [InlineData("public object Get() => ImmutableSortedDictionary<string, object>.Empty.Add(\"a\", _items).WithComparers(StringComparer.OrdinalIgnoreCase)[\"A\"];", true)]
    [InlineData("public object Get(ImmutableDictionary<int, object> input) => input.WithComparers(EqualityComparer<int>.Default)[0];", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(Dictionary<int, IReadOnlyCollection<Id>> items) => items[0];", true)]
    [InlineData("public object Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).ToBuilder().ToImmutable()[0];", true)]
    [InlineData("public ImmutableDictionary<string, IReadOnlyCollection<Id>> Items => ImmutableDictionary<string, IReadOnlyCollection<Id>>.Empty.Add(\"key\", _items.AsReadOnly());", false)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"raw\", _items).WithComparers(StringComparer.Ordinal, EqualityComparer<object>.Default);", true)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"safe\", _items.AsReadOnly()).WithComparers(StringComparer.Ordinal);", false)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"raw\", _items).SetItem(\"other\", 1);", true)]
    [InlineData("public ImmutableDictionary<int, object> Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItem(0, 1);", false)]
    [InlineData("public ImmutableDictionary<int, object> Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItems(new Dictionary<int, object> { [0] = 1 });", false)]
    [InlineData("public ImmutableDictionary<int, object> Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItems(new Dictionary<int, object> { [1] = 1 });", true)]
    [InlineData("public ImmutableDictionary<int, object> Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItem(key, 1);", true)]
    [InlineData("public ImmutableDictionary<int, IReadOnlyCollection<Id>> Items => ImmutableDictionary<int, IReadOnlyCollection<Id>>.Empty.Add(0, _items).SetItem(0, _items.AsReadOnly());", false)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"raw\", _items).SetItems(new Dictionary<string, object> { [\"other\"] = 1 });", true)]
    [InlineData("public ReadOnlyDictionary<string, object> Items => new(new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { [\"value\"] = _items }));", true)]
    [InlineData("public ReadOnlyDictionary<string, object> Items => new(new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { [\"value\"] = 1 }));", false)]
    [InlineData("public ReadOnlyDictionary<string, IReadOnlyCollection<Id>> Items => new(new Dictionary<string, IReadOnlyCollection<Id>> { [\"value\"] = _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlyDictionary<string, IReadOnlyCollection<Id>> Items => new(new Dictionary<string, IReadOnlyCollection<Id>> { [\"value\"] = _items });", true)]
    [InlineData("public ImmutableDictionary<int, IReadOnlyCollection<Id>> Items => new[] { new KeyValuePair<int, IReadOnlyCollection<Id>>(0, _items.AsReadOnly()) }.ToImmutableDictionary();", false)]
    [InlineData("public object Items => new KeyValuePair<int, object>(0, _items).Value;", true)]
    [InlineData("public object Items => new KeyValuePair<object, int>(_items, 0).Key;", true)]
    [InlineData("public object Items => new KeyValuePair<object, int>(_items, 0).Value;", false)]
    [InlineData("public object Items => KeyValuePair.Create<int, object>(0, _items).Value;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => KeyValuePair.Create<int, IReadOnlyCollection<Id>>(0, _items.AsReadOnly()).Value;", false)]
    [InlineData("public object Get(KeyValuePair<int, object> pair) => pair.Value;", false)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>)KeyValuePair.Create<int, object>(0, _items)).Value;", true)]
    [InlineData("public object Get() => ReadPair().Value; private KeyValuePair<int, object> ReadPair() => new(0, 1);", false)]
    [InlineData("public object Get(int key) => new Dictionary<int, object> { [key] = _items, [1] = 0 }[2];", true)]
    [InlineData("public object Get(int key) => new Dictionary<int, object> { [1] = _items, [key] = 0 }[2];", false)]
    [InlineData("public object Get() => new Dictionary<object, object>(capacity: 3) { [1] = _items }[1L];", false)]
    [InlineData("public object Get() => new Dictionary<int, object>(EqualityComparer<int>.Default) { [1] = _items }[2];", true)]
    [InlineData("public object Get() => new Dictionary<int, object>(new Dictionary<int, object> { [0] = 1 })[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Clear()[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Clear().Add(0, _items).Add(1, 1)[1];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Clear().Add(0, _items).Add(1, 1)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Clear().Add(0, _items)[1];", true)]
    [InlineData("public object Get(ImmutableDictionary<int, object> original) => original.SetItem(0, _items)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new Dictionary<int, object> { [0] = _items })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)_items) })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(0, (object)1) })[0];", false)]
    [InlineData("public object Get(bool choose) => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItems(new[] { choose ? KeyValuePair.Create(0, (object)1) : KeyValuePair.Create(1, (object)2) })[0];", true)]
    [InlineData("public object Get(bool choose) => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItems(new[] { choose ? KeyValuePair.Create(0, (object)1) : KeyValuePair.Create(1, (object)2), KeyValuePair.Create(0, (object)3) })[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)_items) })[1];", false)]
    [InlineData("public object Get() => ImmutableSortedDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)_items) })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<string, object>.Empty.SetItems(new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase) { [\"a\"] = 1, [\"A\"] = _items })[\"a\"];", true)]
    [InlineData("public object Get() => ImmutableSortedDictionary<int, object>.Empty.SetItems(new Dictionary<int, object> { [0] = _items })[0];", true)]
    [InlineData("public object Get(IEnumerable<KeyValuePair<int, object>> updates) => ImmutableDictionary<int, object>.Empty.SetItems(updates)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(0, (object)_items) }.Reverse())[0];", false)]
    [InlineData("public object Get(IEnumerable<KeyValuePair<int, object>> updates) => ImmutableDictionary<int, object>.Empty.SetItems(updates.Reverse())[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.AddRange(new[] { KeyValuePair.Create(0, (object)_items) })[0];", true)]
    [InlineData("public object Get() => ImmutableSortedDictionary<int, object>.Empty.AddRange(new[] { KeyValuePair.Create(0, (object)_items) })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).AddRange(new Dictionary<int, object> { [1] = 1 })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).AddRange(new Dictionary<int, object> { [1] = 1 })[1];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.AddRange(new[] { KeyValuePair.Create(0, (object)_items.AsReadOnly()) })[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, 1).AddRange(new[] { KeyValuePair.Create(0, (object)_items) })[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).AddRange(new[] { KeyValuePair.Create(0, (object)1) })[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).AddRange(new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(0, (object)_items) })[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, 1).Add(0, _items)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).AddRange(new[] { KeyValuePair.Create(key, (object)_items) })[1];", true)]
    [InlineData("public object Get(KeyValuePair<int, object> unknown, IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, 1).AddRange(new[] { KeyValuePair.Create(0, (object)_items), unknown })[0];", false)]
    [InlineData("public object Get(KeyValuePair<int, object> unknown) => ImmutableDictionary<int, object>.Empty.Add(0, 1).AddRange(new[] { KeyValuePair.Create(1, (object)_items), unknown })[1];", true)]
    [InlineData("public object Get(int key, IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).AddRange(new[] { KeyValuePair.Create(key, (object)_items), KeyValuePair.Create(0, (object)1), KeyValuePair.Create(0, (object)_items) })[0];", true)]
    [InlineData("public object Get(int key, IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).AddRange(new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(key, (object)_items) })[0];", false)]
    [InlineData("public object Get(int key, IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(key, _items).Add(0, 1)[0];", true)]
    [InlineData("public object Get(int key, IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, 1).Add(key, _items)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(key, _items).SetItem(0, 1).Add(0, 1)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).SetItem(0, 1)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).SetItems(new[] { KeyValuePair.Create(0, (object)1) })[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, 1).SetItem(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).SetItem(0, 1).WithComparers(EqualityComparer<int>.Default, EqualityComparer<object>.Default).SetItem(0, 2)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).WithComparers(EqualityComparer<int>.Default).SetItem(0, 1)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).ToBuilder().ToImmutable().SetItem(0, 1)[0];", true)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items) }.ToImmutableDictionary().SetItem(0, 1)[0];", false)]
    [InlineData("public object Get(Func<ImmutableDictionary<int, object>> create) => create().Clear().Add(0, _items).SetItem(0, 1)[0];", true)]
    [InlineData("public ImmutableDictionary<int, object> Get(ImmutableDictionary<int, object> values) => values.SetItem(0, _items);", true)]
    [InlineData("public ImmutableSortedDictionary<int, object> Get() => ImmutableSortedDictionary<int, object>.Empty.SetItem(0, _items);", true)]
    [InlineData("public object Get() => new KeyValuePair<int, object>().Value;", false)]
    [InlineData("public object Get() => new KeyValuePair<int, object>(value: _items, key: 0).Key;", false)]
    [InlineData("public object Get() => KeyValuePair.Create<int, object>(value: _items, key: 0).Key;", false)]
    [InlineData("public object Get() => new Dictionary<int, object> { [0] = _items }[0];", true)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>)(object)new Box<object>()).Value;", false)]
    [InlineData("public object Get() => new ReadOnlyDictionary<int, object>(null!)[0];", false)]
    [InlineData("public ImmutableDictionary<int, object> Get() => ImmutableDictionary<int, object>.Empty.SetItem(0, 1);", false)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>)new CustomPair()).Value; public sealed class CustomPair { public static implicit operator KeyValuePair<int, object>(CustomPair value) => new(0, 1); }", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Values.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItem(0, 1).Values.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<int, object> { [0] = _items, [0] = 1 }.Values.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(int key) => new Dictionary<int, object> { [key] = _items, [0] = 1 }.Values.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new SortedDictionary<int, object> { [0] = _items }.Values.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new ReadOnlyDictionary<int, object>(new Dictionary<int, object> { [0] = _items }).Values.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Dictionary<int, object> values) => values.Values.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Values.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Values.OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Dictionary<int, object> values) => values.Values.OfType<object>().ToImmutableArray();", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(ImmutableDictionary<int, object>.Empty.Add(0, _items).Values);", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<object, int>.Empty.Add(_items, 0).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<object, int>.Empty.Add(_items.AsReadOnly(), 0).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<object, int> { [_items] = 0 }.Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new ReadOnlyDictionary<object, int>(new Dictionary<object, int> { [_items] = 0 }).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => ImmutableDictionary<object, int>.Empty.Add(_items, 0).Keys.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(ImmutableDictionary<object, int>.Empty.Add(_items, 0).Keys);", true)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<object, int>(new Dictionary<object, int> { [_items] = 0 }).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<int, object>(new Dictionary<int, object> { [0] = _items }) { [0] = 1 }.Values.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<object, int>(new[] { KeyValuePair.Create<object, int>(_items, 0) }).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<KeyValuePair<object, int>> entries) => new Dictionary<object, int>(entries).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<object, int> entry) => new Dictionary<object, int>(new[] { entry }).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableDictionary<int, object> Get() => ToImmutableDictionary(_ => (object)_items); private static ImmutableDictionary<int, object> ToImmutableDictionary(Func<int, object> selector) => ImmutableDictionary<int, object>.Empty;", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { EqualityComparer<object>.Default }.Select(comparer => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, comparer).Add(0, _items).SetItem(0, 1)[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<object> custom) => new[] { custom }.Select(comparer => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, comparer).Add(0, _items).SetItem(0, 1)[0]).ToImmutableArray();", true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key).Add(0, _items)[0];", true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key).SetItem(0, 2).Add(0, _items)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, _items).Remove(key).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key).Add(0, _items).Add(0, 1)[0];", true)]
    [InlineData("public object Get(int key) => new Dictionary<int, object>(ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key))[0];", false)]
    [InlineData("public object Get(int earlier, int removed) => ImmutableDictionary<int, object>.Empty.Add(earlier, _items).SetItem(0, 1).Remove(removed).Add(0, 2)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<int> comparer, int key) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Add(0, 1).Remove(key).WithComparers(EqualityComparer<int>.Default).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Add(0, 1).Remove(0).WithComparers(EqualityComparer<int>.Default).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Add(0, 1).RemoveRange(Array.Empty<int>()).WithComparers(EqualityComparer<int>.Default).Add(0, _items)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _custom).SetItem(0, 1)[0]; private readonly EqualList _custom = [];" + EqualListDeclaration, true)]
    [InlineData("public object Get(int replacement) => ImmutableDictionary<int, object>.Empty.Add(0, new EqualList()).SetItem(0, (long)replacement)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new DerivedList()).SetItems(new[] { KeyValuePair.Create(0, (object)1) })[0]; private class EqualList : List<Id> { public override bool Equals(object? other) => true; public override int GetHashCode() => 0; } private sealed class DerivedList : EqualList;", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)new EqualList()), KeyValuePair.Create(0, (object)1) })[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new DerivedList()).SetItem(0, 1)[0]; private class HiddenList : List<Id> { public new virtual bool Equals(object? other) => true; } private sealed class DerivedList : HiddenList { public override bool Equals(object? other) => true; }", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, new EqualList()).SetItem(key, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(key, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new Id[1]).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new EqualList()).Add(1, 1).SetItem(0, 2).ToImmutableDictionary()[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, 1).Remove(key).ToImmutableDictionary()[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, 1).ToImmutableDictionary()[1];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, IValue>.Empty.Add(0, new TypedEqualList()).SetItem(0, new SafeValue())[0];" + TypedEqualityDeclarations, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, IValue>.Empty.SetItems(new[] { KeyValuePair.Create(0, (IValue)new TypedEqualList()), KeyValuePair.Create(0, (IValue)new SafeValue()) })[0];" + TypedEqualityDeclarations, true)]
    [InlineData("public object? Get() => ImmutableDictionary<int, IValue?>.Empty.Add(0, new TypedEqualList()).SetItem(0, null)[0];" + TypedEqualityDeclarations, false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new TypedEqualList()).SetItem(0, new SafeValue())[0];" + TypedEqualityDeclarations, false)]
    [InlineData("public object Get() => ImmutableDictionary<int, IOtherValue>.Empty.Add(0, new OtherList()).SetItem(0, new OtherValue())[0]; public interface IOtherValue : IEquatable<int>; private sealed class OtherList : List<Id>, IOtherValue { public bool Equals(int other) => true; } private sealed class OtherValue : IOtherValue { public bool Equals(int other) => false; }", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, ImmutableArray<object>>.Empty.Add(0, ImmutableArray.Create<object>(1)).SetItem(0, ImmutableArray<object>.Empty)[0];", false)]
    [InlineData("public ReadOnlyMemory<object> Get() => ImmutableDictionary<int, ReadOnlyMemory<object>>.Empty.Add(0, new ReadOnlyMemory<object>(new object[] { 1 })).SetItem(0, ReadOnlyMemory<object>.Empty)[0];", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(pairs[0].Key, (object)1); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create((object)_items, 0) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(pairs[0].Key, 1); return ImmutableDictionary<object, int>.Empty.SetItems(pairs).Keys.ToImmutableArray(); }).SelectMany(keys => keys).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, (object)_items); pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(1, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[1].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<int, object>[] other) => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, other[0].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, (object)1); return pairs.ToFrozenDictionary()[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<int, RecordBox>.Empty.Add(0, new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Dictionary<int, RecordBox> source) => source.Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public object Get() => new ComparerFactory().WithComparers()[0]; private sealed class ComparerFactory { public ImmutableDictionary<int, object> WithComparers() => ImmutableDictionary<int, object>.Empty; }", false)]
    [InlineData("public object Get() => WithComparers()[0]; private static ImmutableDictionary<int, object> WithComparers() => ImmutableDictionary<int, object>.Empty;", false)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items) }.ToFrozenDictionary()[0];", true)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(1, (object)1) }.ToFrozenDictionary()[1];", false)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(0, (object)1) }.ToFrozenDictionary()[0];", false)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items.AsReadOnly()) }.ToFrozenDictionary()[0];", false)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items) }.ToImmutableDictionary()[0];", true)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(0, (object)_items) }.ToImmutableSortedDictionary()[0];", true)]
    [InlineData("public object Get() => new Dictionary<int, object> { [0] = _items }.ToFrozenDictionary()[0];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = _items, [\"A\"] = 1 }.ToFrozenDictionary()[\"a\"];", false)]
    [InlineData("public object Get() => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = _items, [\"b\"] = 1 }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = 1, [\"A\"] = _items }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = 1, [\"A\"] = _items }.ToFrozenDictionary()[\"A\"];", false)]
    [InlineData("public object Get(string key) => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = 1, [key] = _items }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get(IEqualityComparer<string> comparer) => new Dictionary<string, object>(comparer) { [\"a\"] = 1, [\"b\"] = _items }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase) { [\"a\"] = 1, [\"A\"] = _items }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase) { [\"a\"] = 1, [\"A\"] = _items }.ToFrozenDictionary())[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = _items, [\"A\"] = 1 }.ToFrozenDictionary())[\"a\"];", false)]
    [InlineData("public object Get() => new Dictionary<string, object>(new Dictionary<string, object> { [\"a\"] = _items, [\"b\"] = 1 }.ToFrozenDictionary())[\"b\"];", false)]
    [InlineData("public object Get() => new Dictionary<string, object>(Comparers.OrdinalIgnoreCase) { [\"a\"] = 1, [\"A\"] = _items }.ToFrozenDictionary()[\"a\"]; private static class Comparers { public static IEqualityComparer<string> OrdinalIgnoreCase => StringComparer.OrdinalIgnoreCase; }", true)]
    [InlineData("public object Get() => new SortedDictionary<string, object> { [\"a\"] = _items, [\"b\"] = 1 }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => ImmutableSortedDictionary<string, object>.Empty.Add(\"a\", _items).Add(\"b\", 1).ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { [\"a\"] = _items }.ToFrozenDictionary()[\"a\"];", true)]
    [InlineData("public object Get() => new Dictionary<string, object> { [\"a\"] = _items, [\"a\"] = 1 }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)[\"A\"];", false)]
    [InlineData("public object Get() => new Dictionary<string, object> { [\"a\"] = _items, [\"b\"] = 1 }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)[\"A\"];", true)]
    [InlineData("public object Get(IEnumerable<KeyValuePair<int, object>> values) => values.ToFrozenDictionary()[0];", false)]
    [InlineData("public object Get() => new[] { KeyValuePair.Create(\"a\", (object)_items) }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)[\"A\"];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { KeyValuePair.Create(0, (object)_items) }.ToFrozenDictionary().Values.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { KeyValuePair.Create((object)_items, 0) }.Select(pair => pair.Key).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { ImmutableDictionary<int, object>.Empty.Add(0, _items) }.Select(values => values[0]).ToImmutableArray();", true)]
    public Task Analyze_Should_CheckCollectionProtection_When_UsingDictionaryEntries(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
