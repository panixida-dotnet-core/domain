using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Entities;
using PANiXiDA.Core.Domain.Generators.State;

namespace PANiXiDA.Core.Domain.UnitTests.State;

public sealed class DomainStateAnalyzerTests
{
    private const string EqualListDeclaration =
        " private sealed class EqualList : List<Id> { public override bool Equals(object? other) => true; public override int GetHashCode() => 0; }";

    private const string TypedEqualityDeclarations = """
        public interface IValue : IEquatable<IValue>;
        private sealed class TypedEqualList : List<Id>, IValue { public bool Equals(IValue? other) => true; }
        private sealed class SafeValue : IValue { public bool Equals(IValue? other) => false; }
        """;

    private const string StateTypes = """
        using System;
        using System.Collections;
        using System.Collections.Frozen;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Collections.ObjectModel;
        using System.Linq;
        using System.Threading.Tasks;
        using PANiXiDA.Core.Domain.AggregateRoots;
        using PANiXiDA.Core.Domain.Entities;
        using PANiXiDA.Core.Domain.Enumerations;
        using PANiXiDA.Core.Domain.Identifiers;
        using PANiXiDA.Core.Domain.ValueObjects;

        public readonly record struct Id(Guid Value) : IStronglyTypedId;
        public sealed class Name : ValueObject
        {
            protected override IEnumerable<object?> GetEqualityComponents() => [];
        }

        public sealed class Choice() : Enumeration<Choice>(1, "choice");
        public sealed class Child() : Entity<Id>(default);
        public sealed class OtherRoot() : AggregateRoot<Id>(default);
        public sealed class RootList : List<OtherRoot>;
        public sealed class NonCopyingList : List<object>
        {
            public NonCopyingList(IEnumerable<object> ignored) { }
        }
        public sealed class RecursiveList : List<RecursiveList>;
        public sealed class ExpandingList<T> : List<ExpandingList<List<T>>>;
        public abstract class AbstractValue : ValueObject;

        public sealed class Box<T>
        {
            public Box() { }
            public Box(int capacity) { }
            public T Field = default!;
            public T Value { get; init; } = default!;
        }
        public sealed class Box
        {
            public object Field = 0;
            public object Value { get; init; } = 0;
            public object Hidden { private get; init; } = 0;
            public object WriteOnly { init { } }
            public List<object> Values { get; } = [];
            public object[] Array { get; } = new object[1];
        }
        public sealed record RecordBox(object Value)
        {
            public RecordBox(int number, __arglist) : this(number) { }
            private object _indexed = 0;
            public object Field = 0;
            public object Other { get; init; } = 0;
            public object Hidden { private get; init; } = 0;
            public object this[int index] { get => _indexed; set => _indexed = value; }
        }
        public sealed record RecordBox<T>(T Value)
        {
            public RecordBox(int _, T value) : this(value) { }
        }
        public sealed record RecordBoxWithCollection<T>(T Value)
        {
            public IReadOnlyCollection<Id> Other => new List<Id>();
        }
        public sealed record ComputedRecordBox(object Value)
        {
            public object Value { get; } = 0;
        }
        public sealed class Holder<T>
        {
            public List<T> Values { get; } = [];
            public Box<object> ConfigureAwait() => new();
            public Box<object> Add(T value) => new();
            public Box<object> AsReadOnly() => new();
            public ReadOnlySpan<object> Span => [];
            public object[] ToArray() => [];
        }

        public interface IView
        {
            IReadOnlyCollection<Id> Items { get; }
        }

        public interface IWritableValue
        {
            Id Settable { get; set; }
        }

        public interface IWritableReference
        {
            ref Id Borrow();
        }

        public sealed class CustomView
        {
            public static implicit operator ReadOnlyMemory<Id>(CustomView value) => default;
        }

        public sealed class CustomResult
        {
            public static implicit operator CustomResult(List<Id> value) => new();
            public static implicit operator CustomResult(Id value) => new();
        }

        public static class LegacyFactory
        {
            public static Box<object> Create(__arglist) => new();
        }

        public static class CollectionPayload
        {
            public static Box<T> Capture<T>(IEnumerable<T> values) => new() { Value = values.FirstOrDefault()! };
            public static Box<T> CaptureView<T>(ReadOnlySpan<T> values) => new() { Value = values.IsEmpty ? default! : values[0] };
            public static Box<T> CaptureMutableView<T>(Span<T> values) => CaptureView<T>(values);
            public static void Add(this SortedList<int, object> values, string key, object value) => values.Add(int.Parse(key), value);
        }

        [System.Runtime.CompilerServices.CollectionBuilder(typeof(PatternCollection), nameof(PatternCollection.Create))]
        public sealed class PatternCollection(object[] values)
        {
            public IEnumerator<object> GetEnumerator() => ((IEnumerable<object>)values).GetEnumerator();
            public static PatternCollection Create(ReadOnlySpan<object> values) => new(values.ToArray());
        }
        """;

    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(IEntity).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    [Theory(DisplayName = "State diagnostics describe forbidden fields when aggregate and entity storage types vary")]
    [InlineData("IAggregateRoot", "private Id? _id;", "")]
    [InlineData("IAggregateRoot", "private Name _name = new();", "")]
    [InlineData("IAggregateRoot", "private Choice _choice = new();", "")]
    [InlineData("IAggregateRoot", "private Child _child = new();", "")]
    [InlineData("IAggregateRoot", "private List<Child> _children = [];", "")]
    [InlineData("IAggregateRoot", "private Dictionary<Id, Child> _children = [];", "")]
    [InlineData("IAggregateRoot", "private List<List<Id>> _children = [];", "")]
    [InlineData("IAggregateRoot", "private Dictionary<Id, Queue<Dictionary<Id, Id>>> _items = [];", "")]
    [InlineData("IAggregateRoot", "private IReadOnlyList<Child[]> _children = [];", "")]
    [InlineData("IAggregateRoot", "private Id[,] _ids = new Id[0, 0];", "")]
    [InlineData("IAggregateRoot", "public string Name { get; private set; } = string.Empty;", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private IEnumerable _items = Array.Empty<Id>();", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private List<List<int>> _values = [];", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private OtherRoot _other = new();", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private OtherRoot[] _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private List<OtherRoot[,]> _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private Task<OtherRoot> _other = Task.FromResult(new OtherRoot());", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private Dictionary<Id, IAggregateRoot> _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private RootList _others = [];", "PDOMAIN006")]
    [InlineData("IAggregateRoot", "private RecursiveList _others = [];", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private ExpandingList<Id> _others = [];", "PDOMAIN001")]
    [InlineData("IAggregateRoot", "private Memory<Id> _items;", "")]
    [InlineData("IEntity", "private Name[] _names = [];", "")]
    [InlineData("IEntity", "private Choice _choice = new();", "")]
    [InlineData("IEntity", "private Child _child = new();", "PDOMAIN002")]
    [InlineData("IEntity", "private HashSet<Child> _children = [];", "PDOMAIN002")]
    [InlineData("IEntity", "private OtherRoot _other = new();", "PDOMAIN002")]
    [InlineData("IEntity", "private int _count;", "PDOMAIN002")]
    [InlineData("IEntity", "private ExpandingList<Id> _items = [];", "PDOMAIN002")]
    [InlineData("IEntity", "private dynamic _value;", "PDOMAIN002")]
    public async Task Analyze_Should_CheckStateTypes_When_FieldIsDeclared(string contract, string member, string expected)
    {
        var declaration = contract == "IAggregateRoot" ? "Model() : AggregateRoot<Id>(default)" : "Model : IEntity";
        var source = $$"""
            public sealed class {{declaration}}
            {
                {{member}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory(DisplayName = "Writable state diagnostics identify externally writable members when accessor shapes vary")]
    [InlineData("public Id Value { get; set; }", true)]
    [InlineData("public Id Value { get; internal set; }", true)]
    [InlineData("public Id Value { get; protected internal set; }", true)]
    [InlineData("public Id Value { get; protected set; }", true)]
    [InlineData("public Id Value { get; init; }", true)]
    [InlineData("public Id Value { get; private init; }", true)]
    [InlineData("internal Id Value { get; private set; }", true)]
    [InlineData("public Id Value { get; }", true)]
    [InlineData("private Id Value { get; }", true)]
    [InlineData("public Id Value { get; private set; }", false)]
    [InlineData("public Id Value { set { } }", true)]
    [InlineData("public Id Value { get => _id; private set => _id = value; }", false)]
    [InlineData("protected Id Value => _id;", false)]
    [InlineData("public Id Value { get { return _id; } }", false)]
    [InlineData("public Id Value;", true)]
    [InlineData("internal Id Value;", true)]
    [InlineData("protected internal Id Value;", true)]
    [InlineData("public readonly Id Value;", false)]
    [InlineData("public ref Id Value => ref _id;", true)]
    [InlineData("internal ref Id Borrow() => ref _id;", true)]
    [InlineData("public ref readonly Id Value => ref _id;", false)]
    [InlineData("public ref readonly Id Borrow() => ref _id;", false)]
    [InlineData("Id IWritableValue.Settable { get => _id; set => _id = value; }", true, ", IWritableValue")]
    [InlineData("ref Id IWritableReference.Borrow() => ref _id;", true, ", IWritableReference")]
    public async Task Analyze_Should_ProtectWritableState_When_MemberIsExposed(string member, bool reports, string contract = "")
    {
        var source = $$"""
            public sealed class Model : IEntity{{contract}}
            {
                private Id _id;
                {{member}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(reports ? ["PDOMAIN003"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory(DisplayName = "Public collection diagnostics identify writable collection signatures when types are nested")]
    [InlineData("List<Id>", true)]
    [InlineData("Dictionary<Id, Id>", true)]
    [InlineData("HashSet<Id>", true)]
    [InlineData("Queue<Id>", true)]
    [InlineData("Stack<Id>", true)]
    [InlineData("Id[]", true)]
    [InlineData("Span<Id>", true)]
    [InlineData("Memory<Id>", true)]
    [InlineData("Task<IReadOnlyList<List<Id>>>", true)]
    [InlineData("(Id Id, ImmutableList<Id[]> Items)", true)]
    [InlineData("IEnumerable<Id>", false)]
    [InlineData("IAsyncEnumerable<Id>", false)]
    [InlineData("IReadOnlyDictionary<Id, Id>", false)]
    [InlineData("IReadOnlySet<Id>", false)]
    [InlineData("ReadOnlySpan<Id>", false)]
    [InlineData("ReadOnlyMemory<Id>", false)]
    [InlineData("ImmutableArray<Id>", false)]
    [InlineData("FrozenSet<Id>", false)]
    [InlineData("Task<ReadOnlyCollection<Id>>", false)]
    public async Task Analyze_Should_CheckCollectionSignatures_When_MemberIsPublic(string type, bool reports)
    {
        var source = $$"""
            public sealed class Model : IEntity
            {
                public {{type}} Get() => throw new NotSupportedException();
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(reports ? ["PDOMAIN004"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory(DisplayName = "Exposed collection diagnostics look past the declared type when return expressions vary")]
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
    [InlineData("public object Items => new Dictionary<Id, Id>().AsReadOnly();", false)]
    [InlineData("public object Items => new HashSet<Id>().AsReadOnly();", false)]
    [InlineData("public object Items => Array.AsReadOnly(new Queue<Id>().ToArray());", false)]
    [InlineData("public object Items => _items.ToFrozenSet();", false)]
    [InlineData("public object Items => ImmutableArray<Id>.Empty.ToBuilder();", true)]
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
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object>(new[] { new KeyValuePair<object, object>(_items, 1) }));", true)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object> { [_items] = 1 });", true)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object> { [1] = _items });", true)]
    [InlineData("public ReadOnlyDictionary<object, object> Items => new(new Dictionary<object, object> { [1] = 2 });", false)]
    [InlineData("public object Items => new Box<object> { Value = _items };", true)]
    [InlineData("public Box Items => new() { Value = _items };", true)]
    [InlineData("public RecordBox Items => new RecordBox(1) with { Value = _items };", true)]
    [InlineData("public RecordBox Items => new RecordBox(_items);", true)]
    [InlineData("public RecordBox Items => new RecordBox(_items.AsReadOnly());", false)]
    [InlineData("public RecordBox Items => new RecordBox(_items) { Value = 1 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(_items) with { Value = 1 };", false)]
    [InlineData("public RecordBox Items => new RecordBox(_items) with { Other = 1 };", true)]
    [InlineData("public RecordBox<object> Items => new RecordBox<object>(_items) { Value = 1 };", false)]
    [InlineData("public RecordBox<object> Items => new RecordBox<object>(0, _items);", true)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new(_items.AsReadOnly());", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new(_items);", true)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new(_items) { Value = _items.AsReadOnly() };", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new RecordBox<IReadOnlyCollection<Id>>(_items.AsReadOnly()) with { };", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Items => new RecordBox<IReadOnlyCollection<Id>>(_items) with { Value = _items.AsReadOnly() };", false)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Get(RecordBox<IReadOnlyCollection<Id>> source) => source with { };", true)]
    [InlineData("public RecordBox<IReadOnlyCollection<Id>> Get(RecordBox<IReadOnlyCollection<Id>> source) => source with { Value = _items.AsReadOnly() };", false)]
    [InlineData("public RecordBoxWithCollection<IReadOnlyCollection<Id>> Items => new(_items.AsReadOnly());", true)]
    [InlineData("public object Items => new RecordBox<object>(_items).Value;", true)]
    [InlineData("public object Items => (new RecordBox<object>(_items) with { Value = 1 }).Value;", false)]
    [InlineData("public object Items => (new RecordBox<object>(1) with { Value = _items }).Value;", true)]
    [InlineData("public object Items => new RecordBox<RecordBox<object>>(new(_items)).Value.Value;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => new RecordBox<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Value;", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(RecordBox<IReadOnlyCollection<Id>> source) => source.Value;", true)]
    [InlineData("public ComputedRecordBox Items => new ComputedRecordBox(_items);", false)]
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
    [InlineData("public Model Items => new() { _hidden = _items }; private object _hidden = 0;", false)]
    [InlineData("public Model Items => new() { Hidden = { _items } }; private List<object> Hidden { get; } = [];", false)]
    [InlineData("public object Items => new Box<object> { Field = 1 };", false)]
    [InlineData("public object Items => new Box<Box<object>> { Value = new() { Value = _items } };", true)]
    [InlineData("public object Items => new Box<dynamic> { Value = _items };", true)]
    [InlineData("public dynamic Items => new { Value = (object)_items };", true)]
    [InlineData("public object Items => new { Value = (object)_items }.Value;", true)]
    [InlineData("public object Items => new { Value = (object)_items, Other = (object)1 }.Other;", false)]
    [InlineData("public object Items => new { Nested = new { Value = (object)_items } }.Nested.Value;", true)]
    [InlineData("public object Items => (new { Value = (object)_items } with { Value = 1 }).Value;", false)]
    [InlineData("public object Items => (new { Value = (object)_items } with { }).Value;", true)]
    [InlineData("public object Items => new { Value = (object)_items } with { };", true)]
    [InlineData("public object Items => new { Value = (object)_items } with { Value = 1 };", false)]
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
    [InlineData("public object Items => ImmutableList<object>.Empty.Add(_items)[0];", true)]
    [InlineData("public object Items => ImmutableList<object>.Empty.Add(_items).Add(1)[1];", false)]
    [InlineData("public object Get(int index) => ImmutableList<object>.Empty.Add(_items).Add(1)[index];", true)]
    [InlineData("public object Items => ImmutableArray.Create<object>(_items, 1)[0];", true)]
    [InlineData("public object Items => ImmutableArray.Create<object>(_items, 1)[1];", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly())[0];", false)]
    [InlineData("public object Items => new List<object> { 1, _items }[1];", true)]
    [InlineData("public object Items => new List<object> { 1, _items }[0];", false)]
    [InlineData("public object Items => Array.AsReadOnly(new object[] { _items, 1 })[0];", true)]
    [InlineData("public object Items => new object[] { _items }.First();", true)]
    [InlineData("public object Items => new object[] { 1, _items }.First();", false)]
    [InlineData("public object Items => new object[] { _items, 1 }.Last();", false)]
    [InlineData("public object Items => ImmutableList<object>.Empty.Add(1).Add(_items).Last();", true)]
    [InlineData("public object Items => new object[] { _items }.Single();", true)]
    [InlineData("public object Items => new object[] { _items }.First(value => true);", true)]
    [InlineData("public object Items => new object[] { _items, 1 }.ElementAt(1);", false)]
    [InlineData("public object Items => new object[] { 1, _items }.ElementAt(1);", true)]
    [InlineData("public object Items => Array.Empty<object>().FirstOrDefault((object)_items)!;", true)]
    [InlineData("public object Items => new object[] { 1 }.FirstOrDefault((object)_items)!;", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.Single();", false)]
    [InlineData("public object Items => new ReadOnlyCollection<object>(new List<object> { _items, 1 })[1];", false)]
    [InlineData("public object Items => ((IReadOnlyList<object>)ImmutableList<object>.Empty.Add(_items))[0];", true)]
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
    [InlineData("public object Get(object? value) => value ??= _items;", true)]
    [InlineData("public object Get(object?[] values) => values[0] ??= _items;", true)]
    [InlineData("public object Get() => (new object?[1])[0] ??= _items;", true)]
    [InlineData("public IReadOnlyCollection<Id> Get(Dictionary<int, IReadOnlyCollection<Id>> items) => items[0];", true)]
    [InlineData("public object Get() => new { _items };", true)]
    [InlineData("public object Get() => BoxItems(_items); private static Box<object> BoxItems(dynamic value) => new() { Value = value };", true)]
    [InlineData("public object Items => new Box<object>(1);", false)]
    [InlineData("public object Items => LegacyFactory.Create(__arglist(1));", false)]
    [InlineData("public object Items => new Holder<Id>();", false)]
    [InlineData("public object Items => new Holder<object> { Values = { 1 } };", false)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } };", true)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } }.ConfigureAwait();", false)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } }.Add(1);", false)]
    [InlineData("public object Items => new Holder<object> { Values = { _items } }.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object> Items => new List<object> { _items }.AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new List<object> { 1 }.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object>? Items => new List<object> { _items }?.AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object>? Items => new List<object> { 1 }?.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object>? Items => ((List<object>?)null)?.AsReadOnly();", false)]
    [InlineData("public ReadOnlyCollection<object>? Items => new List<object> { _items }?.AsReadOnly()?.ToList().AsReadOnly();", true)]
    [InlineData("public ReadOnlyCollection<object> Items => new(((List<object>?)new List<object> { _items })?.ToArray() ?? []);", true)]
    [InlineData("public string? Items => new List<object> { _items }?.ToString();", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Add(1);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).ToBuilder().ToImmutable();", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items.AsReadOnly()).ToBuilder().ToImmutable();", false)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items).ToBuilder().MoveToImmutable();", true)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items).ToBuilder().DrainToImmutable();", true)]
    [InlineData("public object Items => ImmutableList<object>.Empty.Add(_items).Add(1).ToBuilder().ToImmutable()[0];", true)]
    [InlineData("public object Items => ImmutableList<object>.Empty.Add(_items).Add(1).ToBuilder().ToImmutable()[1];", false)]
    [InlineData("public object Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).ToBuilder().ToImmutable()[0];", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Get(ImmutableList<IReadOnlyCollection<Id>>.Builder builder) => builder.ToImmutable();", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty;", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items.AsReadOnly());", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items);", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items).Add(_items.AsReadOnly());", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items.AsReadOnly()).RemoveAt(0);", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.AddRange(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }).Reverse();", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Get(ImmutableList<IReadOnlyCollection<Id>> items) => items.Add(_items.AsReadOnly());", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => [.. ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items.AsReadOnly())];", false)]
    [InlineData("public ImmutableQueue<IReadOnlyCollection<Id>> Items => ImmutableQueue<IReadOnlyCollection<Id>>.Empty.Enqueue(_items.AsReadOnly());", false)]
    [InlineData("public ImmutableDictionary<string, IReadOnlyCollection<Id>> Items => ImmutableDictionary<string, IReadOnlyCollection<Id>>.Empty.Add(\"key\", _items.AsReadOnly());", false)]
    [InlineData("public ImmutableHashSet<object> Items => ImmutableHashSet<object>.Empty.Add(_items).WithComparer(EqualityComparer<object>.Default);", true)]
    [InlineData("public ImmutableHashSet<IReadOnlyCollection<Id>> Items => ImmutableHashSet<IReadOnlyCollection<Id>>.Empty.Add(_items.AsReadOnly()).WithComparer(EqualityComparer<IReadOnlyCollection<Id>>.Default);", false)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"raw\", _items).WithComparers(StringComparer.Ordinal, EqualityComparer<object>.Default);", true)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"safe\", _items.AsReadOnly()).WithComparers(StringComparer.Ordinal);", false)]
    [InlineData("public ImmutableHashSet<object> Items => ImmutableHashSet<object>.Empty.WithComparer(new CollectionComparer()); private sealed class CollectionComparer : List<Id>, IEqualityComparer<object> { public new bool Equals(object? x, object? y) => object.Equals(x, y); public int GetHashCode(object obj) => 0; }", true)]
    [InlineData("public ImmutableList<object>? Items => ImmutableList<object>.Empty.Add(_items)?.Add(1);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Reverse();", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(1).Add(2);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Clear();", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items.AsReadOnly()).Clear();", false)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Get(ImmutableList<IReadOnlyCollection<Id>> items) => items.Clear();", false)]
    [InlineData("public object Items => ImmutableList<object>.Empty.Add(_items).Clear().Add(1)[0];", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Remove(_items);", false)]
    [InlineData("public ImmutableList<object> Items => Empty.Add(_items).Remove(_items); private static readonly ImmutableList<object> Empty = ImmutableList<object>.Empty.Add(new List<Id>());", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Remove(_items);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Remove(1);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Add(1).Remove(1);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Add(1).SetItem(1, 2);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Add(1).SetItem(value: 2, index: 0);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(1).SetItem(0, _items).SetItem(0, 2);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(1).SetItem(0, _items);", true)]
    [InlineData("public ImmutableList<IReadOnlyCollection<Id>> Items => ImmutableList<IReadOnlyCollection<Id>>.Empty.Add(_items).SetItem(0, _items.AsReadOnly());", false)]
    [InlineData("public ImmutableList<object> Get(int index) => ImmutableList<object>.Empty.Add(_items).SetItem(index, 1);", true)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items, 1).SetItem(1, 2);", true)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items, 1).SetItem(0, 2);", false)]
    [InlineData("public ImmutableArray<object> Items => ((ImmutableArray<object>)[_items, 1]).SetItem(0, 2);", false)]
    [InlineData("public ImmutableArray<object> Items => ((ImmutableArray<object>)[_items, 1]).SetItem(1, 2);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).GetRange(0, 1);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Add(1).GetRange(count: 1, index: 1);", false)]
    [InlineData("public ImmutableList<object> Get(int index) => ImmutableList<object>.Empty.Add(_items).Add(1).GetRange(index, 1);", true)]
    [InlineData("public ImmutableList<object> Get(int index) => ImmutableList<object>.Empty.Add(_items).GetRange(index, 0);", false)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items, 1).Slice(0, 1);", true)]
    [InlineData("public ImmutableArray<object> Items => ImmutableArray.Create<object>(_items, 1).Slice(1, 1);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(1).Add(_items).GetRange(1, 1).SetItem(0, 2);", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Slice(0, 1);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Replace(_items, 1);", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).Add(1).Replace(1, 2);", true)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"raw\", _items).SetItem(\"other\", 1);", true)]
    [InlineData("public ImmutableDictionary<int, object> Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItem(0, 1);", false)]
    [InlineData("public ImmutableDictionary<int, object> Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItems(new Dictionary<int, object> { [0] = 1 });", false)]
    [InlineData("public ImmutableDictionary<int, object> Items => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItems(new Dictionary<int, object> { [1] = 1 });", true)]
    [InlineData("public ImmutableDictionary<int, object> Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, _items).SetItem(key, 1);", true)]
    [InlineData("public ImmutableDictionary<int, IReadOnlyCollection<Id>> Items => ImmutableDictionary<int, IReadOnlyCollection<Id>>.Empty.Add(0, _items).SetItem(0, _items.AsReadOnly());", false)]
    [InlineData("public ImmutableDictionary<string, object> Items => ImmutableDictionary<string, object>.Empty.Add(\"raw\", _items).SetItems(new Dictionary<string, object> { [\"other\"] = 1 });", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(new List<Id>()).Remove(_items);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_mutable).Remove(_mutable); private List<Id> _mutable = [];", true)]
    [InlineData("public ImmutableList<object> Get(Model other) => ImmutableList<object>.Empty.Add(other._items).Remove(_items);", true)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(Shared).Remove(Shared); private static readonly List<Id> Shared = [];", false)]
    [InlineData("public ImmutableList<object> Items => ImmutableList<object>.Empty.Add(_items).RemoveRange([1]);", true)]
    [InlineData("public ImmutableQueue<object> Items => ImmutableQueue<object>.Empty.Enqueue(_items).Enqueue(1);", true)]
    [InlineData("public object Items => ImmutableStack<object>.Empty.Push(_items).Peek();", true)]
    [InlineData("public object Items => ImmutableStack<object>.Empty.Push(_items).Push(1).Peek();", false)]
    [InlineData("public object Items => ImmutableStack<object>.Empty.Push(_items).Push(1).Pop().PeekRef();", true)]
    [InlineData("public object Items => ImmutableQueue<object>.Empty.Enqueue(_items).Enqueue(1).Peek();", true)]
    [InlineData("public object Items => ImmutableQueue<object>.Empty.Enqueue(1).Enqueue(_items).Peek();", false)]
    [InlineData("public object Items => ImmutableQueue<object>.Empty.Enqueue(1).Enqueue(_items).Dequeue().PeekRef();", true)]
    [InlineData("public object Items => ImmutableStack.CreateRange(new object[] { _items, 1 }).Peek();", false)]
    [InlineData("public object Items => ImmutableQueue.CreateRange(new object[] { _items, 1 }).Peek();", true)]
    [InlineData("public object Items => new List<object>(ImmutableStack<object>.Empty.Push(_items).Push(1))[0];", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => ImmutableStack.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly()).Peek();", false)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly<object>([.. ImmutableList<object>.Empty.Add(_items)]);", true)]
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
    [InlineData("public ReadOnlyDictionary<string, object> Items => new(new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { [\"value\"] = _items }));", true)]
    [InlineData("public ReadOnlyDictionary<string, object> Items => new(new ReadOnlyDictionary<string, object>(new Dictionary<string, object> { [\"value\"] = 1 }));", false)]
    [InlineData("public ReadOnlyDictionary<string, IReadOnlyCollection<Id>> Items => new(new Dictionary<string, IReadOnlyCollection<Id>> { [\"value\"] = _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlyDictionary<string, IReadOnlyCollection<Id>> Items => new(new Dictionary<string, IReadOnlyCollection<Id>> { [\"value\"] = _items });", true)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(ImmutableArray.Create<object>(_items).ToArray());", true)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(new ReadOnlyMemory<object>(new object[] { _items }).ToArray());", true)]
    [InlineData("public ReadOnlyCollection<object> Items => Array.AsReadOnly(new Holder<object> { Values = { _items } }.ToArray());", false)]
    [InlineData("public object Items => new Holder<object>();", false)]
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
    [InlineData("public IReadOnlyCollection<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items);", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly());", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create<IReadOnlyCollection<Id>>(_items.AsReadOnly(), _items);", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create(new IReadOnlyCollection<Id>[] { _items });", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create((ReadOnlySpan<IReadOnlyCollection<Id>>)[_items.AsReadOnly()]);", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => ImmutableArray.Create((ReadOnlySpan<IReadOnlyCollection<Id>>)[.. new IReadOnlyCollection<Id>[] { _items }]);", true)]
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
    [InlineData("public ImmutableDictionary<int, IReadOnlyCollection<Id>> Items => new[] { new KeyValuePair<int, IReadOnlyCollection<Id>>(0, _items.AsReadOnly()) }.ToImmutableDictionary();", false)]
    [InlineData("public object Items => new object[] { _items, 1 }.ToImmutableArray()[1];", false)]
    [InlineData("public ImmutableArray<object> Items => Array.Empty<object>().Append(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.Where(_ => true).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.Where(_ => true).ToArray().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.Where(_ => false).ToArray().ToImmutableArray();", false)]
    [InlineData("public ReadOnlyCollection<object> Items => new(new object[] { 1 }.Append(_items).ToList());", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.OrderBy(_ => 1).ToList().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.ToList().ToImmutableArray();", false)]
    [InlineData("public object Items => new object[] { _items, 1 }.Where(_ => true).ToArray().ToImmutableArray()[1];", false)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.OrderBy(_ => 0).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.OrderByDescending(_ => 0).ThenBy(_ => 1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { 1 }.OrderBy(_ => _items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.OrderBy(item => item.Count).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.AsEnumerable().Reverse().ToImmutableArray();", true)]
    [InlineData("public object Items => Enumerable.Reverse(new object[] { _items, 1 }).First();", false)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.Where(_ => false).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.Where(value => value is List<Id>).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.Where(value => value.Count > 0).ToImmutableArray();", false)]
    [InlineData("public object Items => new object[] { 1, _items }.Where((value, index) => true).First();", false)]
    [InlineData("public ImmutableArray<object> Items => new object[] { 1 }.Prepend(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { _items }.Concat(new object[] { 1 }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Items => new object[] { 1 }.Concat(new object[] { _items }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => Array.Empty<IReadOnlyCollection<Id>>().Append(_items.AsReadOnly()).ToImmutableArray();", false)]
    [InlineData("public object Items => new object[] { 1 }.Append(_items).First();", false)]
    [InlineData("public object Items => new object[] { 1 }.Prepend(_items).First();", true)]
    [InlineData("public object Items => new object[] { _items }.Concat(new object[] { 1 }).ToImmutableArray()[1];", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Items => Create<IReadOnlyCollection<Id>>(_items.AsReadOnly()); private static ImmutableArray<T> Create<T>(T value) => [];", true)]
    [InlineData("public IReadOnlyCollection<ReadOnlyCollection<Id>> Items => ImmutableArray.Create(_items.AsReadOnly());", false)]
    [InlineData("public (object Items, int Count) Get() => (_items, _items.Count);", true)]
    [InlineData("public (object Items, int Count) Get() => (_items.AsReadOnly(), _items.Count);", false)]
    [InlineData("public object Items => new KeyValuePair<int, object>(0, _items).Value;", true)]
    [InlineData("public object Items => new KeyValuePair<object, int>(_items, 0).Key;", true)]
    [InlineData("public object Items => new KeyValuePair<object, int>(_items, 0).Value;", false)]
    [InlineData("public object Items => KeyValuePair.Create<int, object>(0, _items).Value;", true)]
    [InlineData("public IReadOnlyCollection<Id> Items => KeyValuePair.Create<int, IReadOnlyCollection<Id>>(0, _items.AsReadOnly()).Value;", false)]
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
    [InlineData("public object Items => (item: (object)_items, count: 1).item;", true)]
    [InlineData("public object Items => (item: (object)_items, count: 1).Item1;", true)]
    [InlineData("public object Items => (nested: (item: (object)_items, count: 1), other: 2).nested.item;", true)]
    [InlineData("public object Items => (nested: (item: (object)_items, count: (object)1), other: 2).nested.count;", false)]
    [InlineData("public IReadOnlyCollection<Id> Items => ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 1).Item1;", false)]
    [InlineData("public IReadOnlyCollection<Id> Get((IReadOnlyCollection<Id>, int) pair) => pair.Item1;", true)]
    [InlineData("public object Items => GetRaw(); private List<Id> GetRaw() => _items;", true)]
    [InlineData("public object Items => GetUnproven(); private IEnumerable<Id> GetUnproven() => _items.AsReadOnly();", true)]
    [InlineData("public object Items => GetProtected(); private ReadOnlyCollection<Id> GetProtected() => _items.AsReadOnly();", false)]
    [InlineData("public ReadOnlyMemory<Id> Items => new Memory<Id>(_items.ToArray());", false)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => new(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => ReadOnlyMemory<IReadOnlyCollection<Id>>.Empty;", false)]
    [InlineData("public ReadOnlySpan<IReadOnlyCollection<Id>> Items => ReadOnlySpan<IReadOnlyCollection<Id>>.Empty;", false)]
    [InlineData("public ReadOnlySpan<IReadOnlyCollection<Id>> Items => ReadOnlyMemory<IReadOnlyCollection<Id>>.Empty.Span;", false)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => default;", false)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => Empty; private readonly ReadOnlyMemory<IReadOnlyCollection<Id>> Empty = new(new IReadOnlyCollection<Id>[] { new List<Id>() });", true)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => new(new IReadOnlyCollection<Id>[] { _items });", true)]
    [InlineData("public ReadOnlySpan<IReadOnlyCollection<Id>> Items => new(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlySpan<IReadOnlyCollection<Id>> Items => new(in _view); private IReadOnlyCollection<Id> _view = new List<Id>();", true)]
    [InlineData("public ReadOnlySpan<ReadOnlyCollection<Id>> Items => new(in _view); private ReadOnlyCollection<Id> _view = Array.AsReadOnly(Array.Empty<Id>());", false)]
    [InlineData("public object Items => new ReadOnlySpan<IReadOnlyCollection<Id>>(in _view)[0]; private IReadOnlyCollection<Id> _view = new List<Id>();", true)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => new Memory<IReadOnlyCollection<Id>>(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() });", false)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Get(Memory<IReadOnlyCollection<Id>> items) => items;", true)]
    [InlineData("public ReadOnlySpan<IReadOnlyCollection<Id>> Items => new ReadOnlyMemory<IReadOnlyCollection<Id>>(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }).Span;", false)]
    [InlineData("public ReadOnlyMemory<IReadOnlyCollection<Id>> Items => new ReadOnlyMemory<IReadOnlyCollection<Id>>(new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }).Slice(0, 1);", false)]
    [InlineData("public ReadOnlySpan<Id> Items => _items.ToArray();", false)]
    [InlineData("public ReadOnlySpan<Id> Items => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_items);", false)]
    [InlineData("public ReadOnlyMemory<Id> Items => new CustomView();", true)]
    [InlineData("public ReadOnlyMemory<object> Items => new object[] { _items };", true)]
    [InlineData("public ReadOnlyMemory<object> Items => new object[] { 1 };", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new Memory<object>(new object[] { _items });", true)]
    [InlineData("public ReadOnlyMemory<object> Items => new Memory<object>(new object[] { 1 }, 0, 1);", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new Memory<object>();", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new ReadOnlyMemory<object>(new object[] { _items }).Slice(0);", true)]
    [InlineData("public ReadOnlyMemory<object> Items => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Slice(1, 1);", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Slice(1);", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new(new object[] { _items, 1 }, 1, 1);", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new ReadOnlyMemory<object>(new object[] { 1, _items }).Slice(1).Slice(0, 1);", true)]
    [InlineData("public ReadOnlySpan<object> Items => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Span.Slice(1);", false)]
    [InlineData("public ReadOnlyMemory<object> Get(int start) => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Slice(start, 1);", true)]
    [InlineData("public object Items => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Span[0];", true)]
    [InlineData("public object Get() => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Slice(0).Span[1];", false)]
    [InlineData("public object Get() => new ReadOnlyMemory<object>(new object[] { 1, _items }).Slice(1).Span[0];", true)]
    [InlineData("public object Items => new ReadOnlySpan<object>(new object[] { _items, 1 })[1];", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new ReadOnlyMemory<object>(new object[] { 1 }).Slice(0, 1);", false)]
    [InlineData("public ReadOnlyMemory<object> Items => new ReadOnlyMemory<object>(new object[] { _items }).Slice(length: 0, start: 0);", false)]
    [InlineData("public ReadOnlyMemory<object> Get(int length) => new ReadOnlyMemory<object>(new object[] { _items }).Slice(0, length);", true)]
    [InlineData("public ReadOnlyMemory<object> Items => new Memory<object>(new object[] { _items }).Slice(0);", true)]
    [InlineData("public ReadOnlySpan<object> Items => new ReadOnlySpan<object>(new object[] { _items }).Slice(0, 1);", true)]
    [InlineData("public ReadOnlySpan<object> Items => new ReadOnlyMemory<object>(new object[] { _items }).Span;", true)]
    [InlineData("public ReadOnlySpan<object> Items => new ReadOnlyMemory<object>(new object[] { 1 }).Span;", false)]
    [InlineData("public ReadOnlySpan<object> Items => new ReadOnlyMemory<object>(new object[] { _items }).Span.Slice(0);", true)]
    [InlineData("public ReadOnlySpan<object> Items => new Memory<object>(new object[] { _items }).Span;", true)]
    [InlineData("public ReadOnlySpan<object> Items => new Holder<object> { Values = { _items } }.Span;", false)]
    [InlineData("public object Items => new Holder<Id>().Values;", true)]
    [InlineData("public ReadOnlyMemory<object> Items => new object[] { _items }.AsMemory();", true)]
    [InlineData("public ReadOnlySpan<object> Items => new object[] { _items }.AsSpan(0, 1);", true)]
    [InlineData("public ReadOnlySpan<object> Items => new object[] { _items }.AsSpan(0, 0);", false)]
    [InlineData("public ReadOnlySpan<object> Items => MemoryExtensions.AsSpan(length: 1, start: 0, array: new object[] { _items });", true)]
    [InlineData("public ReadOnlyMemory<List<Id>> Items => new Memory<List<Id>>(new[] { _items });", true)]
    [InlineData("public object Items => (CustomResult)_items;", true)]
    [InlineData("public object Items => (CustomResult)default(Id);", false)]
    [InlineData("public IEnumerable<object> Get() { yield return _items; }", true)]
    [InlineData("public IEnumerable<IReadOnlyCollection<Id>> Get() { yield return _items.AsReadOnly(); }", false)]
    [InlineData("public IEnumerable<Id> Get() { foreach (var item in _items) yield return item; }", false)]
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
    [InlineData("public IReadOnlyCollection<Id> this[int index] { get { return _items; } }", true)]
    [InlineData("public IReadOnlyCollection<Id> this[int index] => _items.AsReadOnly();", false)]
    [InlineData("public object Get() { object Local() => _items; return Local().GetHashCode(); }", false)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; } = new List<Id>();", true)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>());", false)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>()); private void Change() => Items = _items;", true)]
    [InlineData("public readonly IReadOnlyCollection<Id> Items = new List<Id>();", true)]
    [InlineData("public readonly IReadOnlyCollection<Id> Items = Array.AsReadOnly(Array.Empty<Id>());", false)]
    [InlineData("public Task<List<Id>> Get() => Fetch(); private Task<List<Id>> Fetch() => Task.FromResult(_items);", true)]
    [InlineData("public async Task<object> Get() => await Fetch(); private Task<object> Fetch() => Task.FromResult<object>(1);", false)]
    [InlineData("public object Get(KeyValuePair<int, object> pair) => pair.Value;", false)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>)KeyValuePair.Create<int, object>(0, _items)).Value;", true)]
    [InlineData("public object Get() => ReadPair().Value; private KeyValuePair<int, object> ReadPair() => new(0, 1);", false)]
    [InlineData("public object Get(Tuple<object> tuple) => tuple.Item1;", false)]
    [InlineData("public object Get() => new Tuple<int, int, int, int, int, int, int, Tuple<object>>(1, 2, 3, 4, 5, 6, 7, new Tuple<object>(_items)).Rest.Item1;", true)]
    [InlineData("public object Get() => new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>>(1, 2, 3, 4, 5, 6, 7, new ValueTuple<object>(_items)).Item8;", true)]
    [InlineData("public object Get(ValueTuple<object> rest) => new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>>(1, 2, 3, 4, 5, 6, 7, rest).Item8;", false)]
    [InlineData("public object Get() => (((object)_items, 0), 0).Item1.Item1;", true)]
    [InlineData("public object Get(int key) => new Dictionary<int, object> { [key] = _items, [1] = 0 }[2];", true)]
    [InlineData("public object Get(int key) => new Dictionary<int, object> { [1] = _items, [key] = 0 }[2];", false)]
    [InlineData("public object Get() => new Dictionary<object, object>(capacity: 3) { [1] = _items }[1L];", false)]
    [InlineData("public object Get() => new Dictionary<int, object>(EqualityComparer<int>.Default) { [1] = _items }[2];", true)]
    [InlineData("public object Get() => new Dictionary<int, object>(new Dictionary<int, object> { [0] = 1 })[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Clear()[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Clear().Add(0, _items).Add(1, 1)[1];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Clear().Add(0, _items).Add(1, 1)[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)1).Clear().Add(0, _items).Add(1, 1)[1];", false)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Clear().Add(0, _items)[1];", true)]
    [InlineData("public object Get(ImmutableDictionary<int, object> original) => original.SetItem(0, _items)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new Dictionary<int, object> { [0] = _items })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)_items) })[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(0, (object)1) })[0];", false)]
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
    [InlineData("public object Get() => ((IReadOnlyList<object>)[1, _items])[0];", false)]
    [InlineData("public object Get() => Array.Empty<object>().ToList()[0];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Reverse().ToList()[0];", false)]
    [InlineData("public object Get(IEnumerable<object> values) => values.Reverse().ToList()[0];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.AsEnumerable().ToList()[1];", false)]
    [InlineData("public object Get() => new object[] { _items }.OrderBy(_ => 0).ToList()[0];", true)]
    [InlineData("public object Get() => new object[] { _items }.Where(_ => false).ToList()[0];", false)]
    [InlineData("public object Get(int limit) => new object[] { _items }.Where(_ => limit > 0).ToList()[0];", true)]
    [InlineData("public object Get() => new List<object> { _items, 1 }.AsReadOnly()[1];", false)]
    [InlineData("public object Get() => Array.AsReadOnly(new object[] { _items, 1 })[1];", false)]
    [InlineData("public object Get(IEnumerable<object> values) => values.Append(_items).First();", true)]
    [InlineData("public object Get(IEnumerable<object> values) => new object[] { 1 }.Concat(values).First();", false)]
    [InlineData("public object Get() => ImmutableHashSet.Create<object>(_items).First();", true)]
    [InlineData("public object Get(ImmutableStack<object> values) => values.Peek();", false)]
    [InlineData("public object Get(ImmutableStack<object> values) => values.First();", false)]
    [InlineData("public object Get() => ImmutableStack<object>.Empty.Peek();", false)]
    [InlineData("public object Get() => new object[] { 1, _items }.Single();", false)]
    [InlineData("public object Get() => new object[] { 1 }.ElementAtOrDefault(2);", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[1U];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[1L];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[1UL];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }[ulong.MaxValue];", false)]
    [InlineData("public object Get() => ((object[])[..new object[] { _items }])[0];", true)]
    [InlineData("public object Get() => (new object[2])[0];", false)]
    [InlineData("public object Get() => ReadOnlySpan<object>.Empty[0];", false)]
    [InlineData("public object Get() => new ReadOnlySpan<object>()[0];", false)]
    [InlineData("public object Get() => ((ReadOnlySpan<object>)new object[] { _items, 1 })[1];", false)]
    [InlineData("public object Get() => ((ReadOnlySpan<object>)new object[] { _items }.AsSpan())[0];", true)]
    [InlineData("public object Get() => new Memory<object>(new object[] { _items }).Span.Slice(2)[0];", false)]
    [InlineData("public object Get() => new Memory<object>(new object[] { _items }).Span.Slice(0, 2)[0];", false)]
    [InlineData("public object Get(int index) => new Memory<object>(new object[] { _items }).Span.Slice(index)[0];", true)]
    [InlineData("public async Task<List<Id>> Get() => await Fetch(); private Task<List<Id>> Fetch() => Task.FromResult(_items);", true)]
    [InlineData("public object Get() => Task.FromResult<object>(_items).Result;", true)]
    [InlineData("public object Get() => Fetch().Result; private Task<object> Fetch() => Task.FromResult<object>(1);", false)]
    [InlineData("public object Get() => new ValueTask<object>(Task.FromResult<object>(1)).Result;", false)]
    [InlineData("public object Get() => Task.FromResult<object>(_items).ConfigureAwait(false).GetAwaiter().GetResult();", true)]
    [InlineData("public object Get() { var local = new { Items = (object)_items }; return local.Items; }", false)]
    [InlineData("public object Get() => (new { Inner = new { Items = (object)_items } }).Inner.Items;", true)]
    [InlineData("public object Get() => (new RecordBox(_items) { Value = 1 }).Value;", false)]
    [InlineData("public object Get() => (new RecordBox(_items) with { Value = 1 }).Value;", false)]
    [InlineData("public object Get() => new RecordBox<RecordBox>(new RecordBox(_items)).Value.Value;", true)]
    [InlineData("public RecordBoxWithField<IReadOnlyCollection<Id>> Get() => new(_items.AsReadOnly()); public sealed record RecordBoxWithField<T>(T Value) { public readonly IReadOnlyCollection<Id> Items = new List<Id>(); }", true)]
    [InlineData("public IList<object> Get() => new Memory<object>(new object[] { _items }).Span.ToArray();", true)]
    [InlineData("public Span<object> Get() => new Memory<object>(new object[] { _items }).Span;", true)]
    [InlineData("public ImmutableArray<List<Id>> Get() => new[] { _items }.ToImmutableArray();", true)]
    [InlineData("public ImmutableList<List<Id>> Get() => ImmutableList.Create(_items).ToBuilder().ToImmutable();", true)]
    [InlineData("public ReadOnlyCollection<List<Id>> Get() => new(new[] { _items });", true)]
    [InlineData("public ReadOnlyCollection<List<Id>> Get() => Array.AsReadOnly(new[] { _items });", true)]
    [InlineData("public ImmutableList<List<Id>> Get() => ImmutableList.Create(_items).SetItem(0, _items);", true)]
    [InlineData("public ImmutableList<List<Id>> Get(int index) => ImmutableList.Create(_items).SetItem(index, _items);", true)]
    [InlineData("public ImmutableList<object> Get() => ImmutableList.Create<object>(1).Replace(1, _items, null);", true)]
    [InlineData("public ImmutableList<object> Get() => ImmutableList.Create<object>(1).Replace(1, 2, null);", false)]
    [InlineData("public ImmutableDictionary<int, object> Get(ImmutableDictionary<int, object> values) => values.SetItem(0, _items);", true)]
    [InlineData("public ImmutableSortedDictionary<int, object> Get() => ImmutableSortedDictionary<int, object>.Empty.SetItem(0, _items);", true)]
    [InlineData("public List<Id> Get(IEnumerable<List<Id>> values) => values.First();", true)]
    [InlineData("public object Get() => new object[] { 1 }.FirstOrDefault(_ => true, _items);", true)]
    [InlineData("public object Get() => new object[] { 1 }.FirstOrDefault(_ => true, 2);", false)]
    [InlineData("public object Get() => new object[] { _items }.FirstOrDefault(_ => true, 2);", true)]
    [InlineData("public object Get() => Array.Empty<object>().FirstOrDefault(_items);", true)]
    [InlineData("public List<Id> Get(ImmutableStack<List<Id>> items) => items.Peek();", true)]
    [InlineData("public object Get() => ImmutableQueue<object>.Empty.Dequeue().Peek();", false)]
    [InlineData("public object Get(int i) => ImmutableList.Create<object>(1, _items).AddRange(new object[] { 2 })[i];", true)]
    [InlineData("public Box<object> Get(bool select) => CollectionPayload.Capture(select ? new object[] { 1 } : new object[] { _items });", true)]
    [InlineData("public Box<object> Get(bool select) => CollectionPayload.Capture(select ? new object[] { _items } : Array.Empty<object>());", true)]
    [InlineData("public Box<object> Get(object[]? first) => CollectionPayload.Capture(first ?? new object[] { _items });", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items } ?? Array.Empty<object>());", true)]
    [InlineData("public Box<object> Get(bool select) => CollectionPayload.Capture(select switch { true => new object[] { 1 }, _ => new object[] { _items } });", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture<object>([1, ..new object[] { _items }]);", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new List<object>(new object[] { _items }));", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items }.ToList());", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureView<object>(new Memory<object>(new object[] { _items }).Span);", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureView<object>(new ReadOnlySpan<object>(new object[] { _items }).Slice(1));", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureView<object>(new object[] { _items }.AsSpan(0, 0));", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureView<object>(new Holder<object>().Span);", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureMutableView(new object[] { _items }.AsSpan(0, 0));", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureMutableView(new object[] { _items }.AsSpan());", true)]
    [InlineData("public object Get() => new SortedList<int, object> { Capacity = 1 }[0];", false)]
    [InlineData("public object Get() => new List<object> { Capacity = 1 }[0];", false)]
    [InlineData("public object Get() => new List<object>(CapacitySource())[0]; private IEnumerable<object> CapacitySource() => new object[] { 1 };", false)]
    [InlineData("public object Get() => new DerivedRecord().Value; public record BaseRecord(object Value); public sealed record DerivedRecord() : BaseRecord(1);", false)]
    [InlineData("public object Get() => _items.ToImmutableDictionary(id => id, id => id);", false)]
    [InlineData("public object Get() => ToImmutableArray(); private ImmutableArray<Id> ToImmutableArray() => [];", false)]
    [InlineData("public IReadOnlyCollection<Id> Get(List<IReadOnlyCollection<Id>> items) => items[0];", true)]
    [InlineData("public object Get() => new RecordBox(_items) { Other = 1 }.Value;", true)]
    [InlineData("public object Get() => (new RecordBox(_items) with { Other = 1 }).Value;", true)]
    [InlineData("public object Get(Box<RecordBox> holder) => holder.Value.Value;", false)]
    [InlineData("public object Get() { var local = new { Inner = new { Items = (object)_items } }; return local.Inner.Items; }", false)]
    [InlineData("public object Get() => new KeyValuePair<int, object>().Value;", false)]
    [InlineData("public object Get() => new KeyValuePair<int, object>(value: _items, key: 0).Key;", false)]
    [InlineData("public object Get() => KeyValuePair.Create<int, object>(value: _items, key: 0).Key;", false)]
    [InlineData("public object Get() => ReadTuple().Item1; private Tuple<object> ReadTuple() => new(1);", false)]
    [InlineData("public object Get() => new DerivedTuple().Item1; public sealed class DerivedTuple() : Tuple<object>(1);", false)]
    [InlineData("public object Get(Box<Tuple<object>> source) => source.Value.Item1;", false)]
    [InlineData("public object Get() => new Tuple<object, object>(2, _items).Item1;", false)]
    [InlineData("public object Get() => Tuple.Create<object, object>(2, _items).Item1;", false)]
    [InlineData("public object Get() => new Box<object>()[0]; public sealed class Box<T> { public object this[int index] => index; }", false)]
    [InlineData("public object Get() => new Box<object, object>()[0]; public sealed class Box<T, U> { public object this[int index] => index; }", false)]
    [InlineData("public object Get() => new List<object>(capacity: 1)[0];", false)]
    [InlineData("public object Get() => new ReadOnlyCollection<object>(new List<object> { _items, 1 })[1];", false)]
    [InlineData("public object Get() => new Dictionary<int, object> { [0] = _items }[0];", true)]
    [InlineData("public object Get() => new SortedList<int, object>(capacity: 1) { {0, _items} }[1];", true)]
    [InlineData("public object Get() => new ValueTask<object>().Result;", false)]
    [InlineData("public object Get() => new TaskCompletionSource<object>().Task.Result;", false)]
    [InlineData("public object Get() => new CustomResult().Result; public sealed class CustomResult { public object Result => 1; }", false)]
    [InlineData("public object Get() => Task.FromResult<object>(_items).GetAwaiter().GetResult();", true)]
    [InlineData("public object Get() => new CustomAwaitable().GetAwaiter().GetResult(); public sealed class CustomAwaitable { public CustomAwaitable GetAwaiter() => this; public object GetResult() => 1; }", false)]
    [InlineData("public Span<object> Get() => new Span<object>(new object[] { _items }).Slice(0);", true)]
    [InlineData("public Memory<object> Get() => new Memory<object>(new object[] { _items }).Slice(0);", true)]
    [InlineData("public ImmutableHashSet<List<Id>> Get() => ImmutableHashSet.Create(_items).Remove(_items);", true)]
    [InlineData("public object Get(IEnumerable<object> items) => items.FirstOrDefault(_items);", true)]
    [InlineData("public object Get() => Array.Empty<object>().FirstOrDefault(1);", false)]
    [InlineData("public object Get() => new object[] { 1 }.First(_ => true);", false)]
    [InlineData("public object Get(int start) => new ReadOnlySpan<object>(new object[] { _items }).Slice(start)[0];", true)]
    [InlineData("public object Get() => new ReadOnlySpan<object>(new object[] { _items }).Slice(-1)[0];", false)]
    [InlineData("public object Get() => new object[] { _items }.AsSpan().ToArray()[0];", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.AsSpan().ToArray()[1];", false)]
    [InlineData("public object Get(IEnumerable<object> items) => items.Append(_items).ToArray()[0];", true)]
    [InlineData("public IReadOnlyCollection<Id> Get(IEnumerable<IReadOnlyCollection<Id>> items) => items.ToArray()[0];", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture<object>(ImmutableArray.Create<object>(_items));", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture<object>(new List<object>(capacity: 1));", false)]
    [InlineData("public object Get() => (new ValueTuple<object, int>(_items, 1) { Item2 = 2 }).Item1;", true)]
    [InlineData("public object Get(((object, int), int) pair) => pair.Item1.Item1;", false)]
    [InlineData("public object Get() => (((object, int))((object)_items, 1)).Item1;", true)]
    [InlineData("public object Get() => new RecordBox(_items) { Field = 0 }.Value;", true)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>)(object)new Box<object>()).Value;", false)]
    [InlineData("public object Get() => new ReadOnlyDictionary<int, object>(null!)[0];", false)]
    [InlineData("public object Get() => (new object[2]).ToList()[0];", false)]
    [InlineData("public ImmutableArray<List<Id>> Get() => [_items];", true)]
    [InlineData("public ReadOnlySpan<int> Get() => [1, 2];", false)]
    [InlineData("public object Get() => Array.Empty<object>().First();", false)]
    [InlineData("public object Get() => FromValue(_items).ConfigureAwait(false); private Task<object> FromValue(object value) => Task.FromResult(value);", true)]
    [InlineData("public object Get() => Empty[0]; private static ImmutableArray<object> Empty { get; set; } = [];", false)]
    [InlineData("public object Get() => Empty[0]; private static ImmutableArray<object> Empty = [];", false)]
    [InlineData("public object Get() => GetMemory().Span[0]; private ReadOnlyMemory<object> GetMemory() => default;", false)]
    [InlineData("public object Get(ReadOnlyMemory<object> memory) => memory.Span[0];", false)]
    [InlineData("public object Get(int start) => Array.Empty<object>().AsSpan(start)[0];", false)]
    [InlineData("public object Get() => ((ReadOnlySpan<object>)new CustomSpan()).Slice(0)[0]; public sealed class CustomSpan { public static implicit operator ReadOnlySpan<object>(CustomSpan value) => default; }", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.CaptureView<object>(new CustomSpan()); public sealed class CustomSpan { public static implicit operator ReadOnlySpan<object>(CustomSpan value) => default; }", false)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(new Span<object>(new object[] { _items }))[0];", true)]
    [InlineData("public Box<object> Get(object[] items) => CollectionPayload.CaptureMutableView(items.AsSpan());", false)]
    [InlineData("public ImmutableDictionary<int, object> Get() => ImmutableDictionary<int, object>.Empty.SetItem(0, 1);", false)]
    [InlineData("public object Get() => new ValueTuple<object, int, int, int, int, int, int, ValueTuple<object>>(_items, 2, 3, 4, 5, 6, 7, new ValueTuple<object>(1)) { Rest = new ValueTuple<object>(2) }.Item1;", true)]
    [InlineData("public object Get() => new RecordBox<object>(1, _items).Value;", false)]
    [InlineData("public object Get() => new SortedList<int, object> { {\"0\", _items} }[0];", false)]
    [InlineData("public object Get() => new ObservableCollection<object> { 1, _items }.First();", true)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(new object[] { _items }, 0, 1)[0];", true)]
    [InlineData("public object Get() => new Holder<object>().Span[0];", false)]
    [InlineData("public object Get() => ((ReadOnlySpan<object>)(object[])null!)[0];", false)]
    [InlineData("public Tuple<object> Get() => new(_items);", true)]
    [InlineData("public RecordBox<List<Id>> Get() => new(_items);", true)]
    [InlineData("public object Get() => (((long, object))new ValueTuple<int, object>(0, 1)).Item2;", false)]
    [InlineData("public object Get() => ((KeyValuePair<int, object>)new CustomPair()).Value; public sealed class CustomPair { public static implicit operator KeyValuePair<int, object>(CustomPair value) => new(0, 1); }", false)]
    [InlineData("public object Get() => ((ReadOnlySpan<object>)null)[0];", false)]
    [InlineData("public ImmutableArray<object> Get() => Empty().ToImmutableArray(); private object[] Empty() => [];", false)]
    [InlineData("public PatternCollection Get() => [1, _items];", true)]
    [InlineData("public PatternCollection Get() => [1, _items.AsReadOnly()];", false)]
    [InlineData("public int[] Get() => [1, 2];", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Skip(0).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Skip(1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Skip(-1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Skip(2).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.Take(1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.SkipLast(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.SkipLast(1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.TakeLast(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.TakeLast(1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(int count) => new object[] { _items }.Skip(count).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Range range) => new object[] { _items }.Take(range).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Append(_items).Take(0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Append(_items).Take(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Append(_items).TakeLast(-1).ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Skip(1).ToList()[0];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Take(1).First();", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items }.Take(1));", true)]
    [InlineData("public ImmutableArray<object> Get() => Skip(0).ToImmutableArray(); private IEnumerable<object> Skip(int count) => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Cast<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items.AsReadOnly() }.Cast<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[,] { { _items } }.Cast<object>().ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[,,] { { { _items, 1 }, { 2, 3 } } }.Cast<object>().Last();", false)]
    [InlineData("public object Get() => new object[,] { { 1, 2 }, { _items, 3 } }.Cast<object>().ElementAt(2);", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[,] { { _items.AsReadOnly() } }.Cast<object>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Cast<object>().Last();", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Cast<object>().First();", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items }.Cast<object>());", true)]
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
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items.AsReadOnly(), (long)1 }.OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items, 1 }.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<CustomResult> Get() => new object[] { _items }.OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Append(_items).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items }.OfType<object>().First();", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new object[] { _items }.OfType<object>());", true)]
    [InlineData("public object Get() => new object[] { (List<Id>)_items }.OfType<List<Id>>().First();", true)]
    [InlineData("public ImmutableArray<object> Get() => new Memory<Id>[] { new Memory<Id>(new Id[1]) }.OfType<object>().ToImmutableArray();", true)]
    [InlineData("public object Get(bool choose) => new object[] { choose ? (object)new ValueTuple<object, int>(_items, 1) : new object() }.OfType<ValueTuple<object, int>>().First();", true)]
    [InlineData("public ImmutableArray<object> Get(Memory<Id>? memory) => new Memory<Id>?[] { memory }.OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<Id?> Get() => new object[] { _items, default(Id) }.OfType<Id?>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { _items, (long)1 }.OfType<object>().Last();", false)]
    [InlineData("public object Get() => new object?[] { null, _items, 1 }.OfType<object>().ElementAt(1);", false)]
    [InlineData("public int Get() => new object[] { _items, 1 }.OfType<int>().First();", false)]
    [InlineData("public object Get(object? candidate) => new object?[] { candidate, _items }.OfType<object>().First();", true)]
    [InlineData("public object Get(IEnumerable<object> values) => values.Append(_items).OfType<object>().First();", true)]
    [InlineData("public ImmutableArray<int> Get(bool include) => new object[] { _items, 1 }.Where(_ => include).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool include) => new object[] { _items }.Where(_ => include).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<CustomResult> Get(bool include) => new object[] { _items }.Where(_ => include).OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items, 1 }.OrderBy(_ => 0).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get(bool include) => new object[] { _items, 1 }.Where(_ => include).ToArray().OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values, int count) => values.Append(_items).Take(count).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get(IEnumerable<object> values) => values.Concat(new object[] { _items, 1 }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Concat(new object[] { _items }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => new object[] { _items }.Concat(values).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get(IEnumerable<IReadOnlyCollection<Id>> values) => values.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<string> Get(IEnumerable<IReadOnlyCollection<Id>> values) => values.OfType<string>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<DayOfWeek> Get(IEnumerable<IReadOnlyCollection<Id>> values) => values.OfType<DayOfWeek>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(object? candidate) => new object?[] { candidate, _items }.OfType<object>().OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(object, int)> Get(IEnumerable<object> values) => values.Append((_items, 1)).OfType<(object, int)>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(object, int)> Get(IEnumerable<object> values) => values.Append(new ValueTuple<object, int>(_items, 1)).OfType<(object, int)>().ToImmutableArray();", true)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(_items).First();", true)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(1, _items).First();", false)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(1, _items).Last();", true)]
    [InlineData("public object Get() => ImmutableArray.Create<object>(_items.AsReadOnly()).Single();", false)]
    [InlineData("public object Get() => First(); private object First() => 1;", false)]
    [InlineData("public ImmutableArray<object> Get() => ReadValues().OfType<object>().ToImmutableArray(); private IEnumerable<object> ReadValues() => [1];", false)]
    [InlineData("public ImmutableArray<CustomResult> Get(bool choose) => (choose ? new object[] { _items } : new object[] { 1 }).OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => (choose ? new object[] { _items } : new object[] { 1 }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object[]? values) => (values ?? new object[] { _items }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => (new object[] { _items } ?? Array.Empty<object>()).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<CustomResult> Get(bool choose) => (choose switch { true => new object[] { _items }, _ => new object[] { 1 } }).OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<CustomResult> Get(IEnumerable<object> values) => ((object[])[.. values, _items]).OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => ((object[])[.. values, _items]).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<object>().DefaultIfEmpty(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1 }.DefaultIfEmpty(_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.DefaultIfEmpty(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.DefaultIfEmpty(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.DefaultIfEmpty(1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.DefaultIfEmpty().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Concat(values).DefaultIfEmpty(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Select(value => value).DefaultIfEmpty(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.Append(1).DefaultIfEmpty(_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<object>().DefaultIfEmpty().DefaultIfEmpty(_items).ToImmutableArray();", false)]
    [InlineData("public object? Get() => Array.Empty<object>().DefaultIfEmpty().FirstOrDefault();", false)]
    [InlineData("public object Get() => Array.Empty<object>().DefaultIfEmpty(_items).First();", true)]
    [InlineData("public object Get() => new object[] { 1 }.DefaultIfEmpty(_items).First();", false)]
    [InlineData("public ImmutableArray<int> Get(IEnumerable<object> values) => values.DefaultIfEmpty(_items).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> values) => values.DefaultIfEmpty(_items).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(Array.Empty<object>().DefaultIfEmpty(_items));", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, -1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(int count) => Enumerable.Repeat<object>(_items, count).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items.AsReadOnly(), 1).ToImmutableArray();", false)]
    [InlineData("public object Get() => Enumerable.Repeat<object>(_items, 1).First();", true)]
    [InlineData("public object? Get() => Enumerable.Repeat<object>(_items, 0).FirstOrDefault();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(1, int.MaxValue).DefaultIfEmpty(_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(int count) => Enumerable.Repeat<object>(1, count).DefaultIfEmpty(_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => Enumerable.Repeat<object>(_items, 2).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 2).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(Enumerable.Repeat<object>(_items, 2));", true)]
    [InlineData("public ImmutableArray<object> Get() => Repeat(_items, 1).ToImmutableArray(); private IEnumerable<object> Repeat(object value, int count) => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 2).Skip(2).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 2).Skip(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, int.MaxValue).Take(10).SkipLast(10).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, int.MaxValue).TakeLast(10).Skip(8).ToImmutableArray();", true)]
    [InlineData("public object? Get() => Enumerable.Repeat<object>(_items, 2).Skip(2).FirstOrDefault();", false)]
    [InlineData("public object Get() => Enumerable.Repeat<object>(_items, 2).Skip(1).First();", true)]
    [InlineData("public object Get() => Enumerable.Repeat<object>(_items, 3).Skip(1).First();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, 2).OfType<object>().Skip(1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(1, 3).Skip(1).DefaultIfEmpty(_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => (object)_items.AsReadOnly()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Empty<int>().Select(_ => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => new[] { 0 }.Select(_ => { if (choose) return 1; return (object)_items; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select<int, object>(_ => { object Local() => _items; Func<object> nested = () => _items; return 1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, object> selector) => new[] { 0 }.Select(selector).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(element => (object)element).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select((element, index) => (object)index).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new ValueTuple<object, int>(_items, 1) }.Select(value => (object)value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.Select(_ => (object)_items).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => (object)_items).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(new[] { 0 }.Select(_ => (object)_items));", true)]
    [InlineData("public ImmutableArray<object> Get() => Select().ToImmutableArray(); private IEnumerable<object> Select() => [1];", false)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(element => element).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => (object)(CustomResult)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get() => new[] { 0 }.Select(SelectItems).ToImmutableArray(); private IReadOnlyCollection<Id> SelectItems(int _) => _items;", true)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get() => Array.Empty<int>().Select(SelectItems).ToImmutableArray(); private IReadOnlyCollection<Id> SelectItems(int _) => _items;", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get(Func<int, IReadOnlyCollection<Id>> select) => new[] { 0 }.Select(select).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.Select(SelectItems).OfType<int>().ToImmutableArray(); private IReadOnlyCollection<Id> SelectItems(int _) => _items;", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(SelectItems).OfType<object>().ToImmutableArray(); private IReadOnlyCollection<Id> SelectItems(int _) => _items;", true)]
    [InlineData("public ImmutableArray<object> Get() => new object?[] { _items }.Select(item => item ?? new object()).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object?[] { _items.AsReadOnly() }.Select(item => item ?? new object()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object?[] { null }.Select(item => item ?? (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => new object[] { _items }.Select(item => choose ? item : 1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => new object[] { _items }.Select(item => choose ? 1 : item).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => new object[] { _items }.Select(item => choose switch { true => 1, _ => item }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object?[] { _items, 1 }.Select(item => item ?? new object()).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(1..2).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.Take(1..2).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(^1..).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(..^1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(2..1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(3..5).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Take(^5..^1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Index start) => new object[] { _items, 1 }.Take(start..).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int end) => new object[] { _items, 1 }.Take(1..end).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int end) => new object[] { _items, 1 }.Take(..^end).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat<object>(_items, int.MaxValue).Take(^0..).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Range range) => Enumerable.Repeat<object>(_items, 2).Take(range).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<Tuple<object>> Get() => new object[] { _items }.Select(item => new Tuple<object>(item)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<Tuple<object>> Get() => new object[] { _items.AsReadOnly() }.Select(item => new Tuple<object>(item)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new object[] { _items }.Select(item => (0, item)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<RecordBox> Get() => new object[] { _items }.Select(item => new RecordBox(item)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => (object)new { Value = item }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => new Tuple<object>(item)).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => new Tuple<object>(item)).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select((item, index) => (object)index).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(outer => (object)new[] { 0 }.Select(inner => new Tuple<object>(outer)).ToImmutableArray()).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Distinct().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items.AsReadOnly() }.Distinct().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.DistinctBy(_ => 0).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items }.DistinctBy(_ => 0).First();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1 }.Distinct().DefaultIfEmpty(_items).ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Distinct().First();", true)]
    [InlineData("public object Get(IEnumerable<object> values) => values.Append(_items).Distinct().First();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Distinct().OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<CustomResult> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).OfType<CustomResult>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => new Tuple<object>(item).Item1).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => (item, 0).Item1).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<Tuple<object>> Get() => new object[] { _items }.Select(item => Tuple.Create(1, 2, 3, 4, 5, 6, 7, item).Rest).OfType<Tuple<object>>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(_ => 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.DistinctBy(_ => 0).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(_ => 0, comparer: null).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(_ => 0, EqualityComparer<int>.Default).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<int> comparer) => new object[] { 1, _items }.DistinctBy(_ => 0, comparer).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(_ => (string?)null).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<object, int> selector) => new object[] { 1, _items }.DistinctBy(selector).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Append(1).DistinctBy(_ => 0).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(Key).ToImmutableArray(); private int Key(object value) => 0;", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.DistinctBy(value => { var key = value; return key; }).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(^1);", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(^2);", true)]
    [InlineData("public object? Get() => new object[] { _items, 1 }.ElementAtOrDefault(^3);", false)]
    [InlineData("public object Get(int index) => new object[] { _items, 1 }.ElementAt(^index);", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt((Index)1);", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(new Index(1, fromEnd: true));", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(new Index(0));", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(new Index());", true)]
    [InlineData("public object Get(int index) => new object[] { _items, 1 }.ElementAt(new Index(index));", true)]
    [InlineData("public object Get(bool fromEnd) => new object[] { _items, 1 }.ElementAt(new Index(1, fromEnd));", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(Index.Start);", true)]
    [InlineData("public object? Get() => new object[] { _items, 1 }.ElementAtOrDefault(Index.End);", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.ElementAt(Start); private Index Start => Index.Start;", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableArray.Create(0).Select(_ => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableArray.Create(0).Select(_ => (object)_items.AsReadOnly()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableArray<int>.Empty.Select(_ => (object)_items).ToImmutableArray();", false)]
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
    [InlineData("public ImmutableArray<object> Get() => Values.ToImmutableArray(); private IEnumerable<object> Values => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<object, int>.Empty.Add(_items, 0).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<object, int>.Empty.Add(_items.AsReadOnly(), 0).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<object, int> { [_items] = 0 }.Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new ReadOnlyDictionary<object, int>(new Dictionary<object, int> { [_items] = 0 }).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => ImmutableDictionary<object, int>.Empty.Add(_items, 0).Keys.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public Box<object> Get() => CollectionPayload.Capture(ImmutableDictionary<object, int>.Empty.Add(_items, 0).Keys);", true)]
    [InlineData("public ImmutableArray<object> Get() => Keys.ToImmutableArray(); private IEnumerable<object> Keys => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<object, int>(new Dictionary<object, int> { [_items] = 0 }).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<int, object>(new Dictionary<int, object> { [0] = _items }) { [0] = 1 }.Values.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new Dictionary<object, int>(new[] { KeyValuePair.Create<object, int>(_items, 0) }).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<KeyValuePair<object, int>> entries) => new Dictionary<object, int>(entries).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<object, int> entry) => new Dictionary<object, int>(new[] { entry }).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items.AsReadOnly() }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.SelectMany((item, index) => new object[] { index, item }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => true)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool include) => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => include)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { _items.AsReadOnly() }.SelectMany(values => new[] { 0 }.Select(_ => (object)values)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { _items }.SelectMany(values => new[] { 0 }.Select(_ => values)).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => false)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items } }.SelectMany(values => values.Take(1)).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items }, new object[] { _items } }.SelectMany(values => values.Skip(1)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items } }.SelectMany(values => values.OfType<object>()).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { 0, _items } }.SelectMany(values => values.OfType<int>()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat(new object[] { _items }, 2).SelectMany(values => values.Where(_ => true)).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items } }.SelectMany(values => values).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object[]> input) => input.SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(object[] values) => new[] { 0 }.SelectMany(_ => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<int>().SelectMany(_ => new object[] { _items }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }, (source, item) => source).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { 0 }, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => include ? new[] { 0 } : Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.Select(include => { include = true; return include ? (object)_items : 0; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => { item ??= new object(); return item; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(item => { item ??= new object(); return item; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(item => { item ??= new object(); return item; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get() => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.Select(item => { item = _items; return item; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.Select(item => { item = _items; return item; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new IReadOnlyCollection<Id>[] { _items.AsReadOnly() }.Select(item => { item = _items; return item; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(items => { items ??= []; return items; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(items => { items ??= []; return items; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items } }.SelectMany(items => { items ??= []; return items; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<IReadOnlyCollection<Id>> Get() => new[] { new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } }.SelectMany(items => { items = new IReadOnlyCollection<Id>[] { _items }; return items; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } }.SelectMany(items => { items = new IReadOnlyCollection<Id>[] { _items }; return items; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new IReadOnlyCollection<Id>[] { _items.AsReadOnly() } }.SelectMany(items => { items = new IReadOnlyCollection<Id>[] { _items }; return items; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableDictionary<int, object> Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items);", true)]
    [InlineData("public ImmutableDictionary<object, int> Get() => new[] { 0 }.ToImmutableDictionary(_ => (object)_items, value => value);", true)]
    [InlineData("public ImmutableDictionary<int, object> Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items.AsReadOnly());", false)]
    [InlineData("public ImmutableDictionary<int, object> Get() => new object[] { _items }.ToImmutableDictionary(_ => 0, value => value);", true)]
    [InlineData("public ImmutableDictionary<int, object> Get() => new object[] { _items }.ToImmutableDictionary(_ => 0);", true)]
    [InlineData("public ImmutableDictionary<int, object> Get() => Array.Empty<int>().ToImmutableDictionary(value => value, _ => (object)_items);", false)]
    [InlineData("public ImmutableSortedDictionary<int, object> Get() => new[] { 0 }.ToImmutableSortedDictionary(value => value, _ => (object)_items);", true)]
    [InlineData("public FrozenDictionary<int, object> Get() => new[] { 0 }.ToFrozenDictionary(value => value, _ => (object)_items);", true)]
    [InlineData("public ImmutableDictionary<int, object> Get(Func<int, object> project) => new[] { 0 }.ToImmutableDictionary(value => value, project);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items).Values.ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items).Values;", true)]
    [InlineData("public ImmutableDictionary<int, object> Get() => ToImmutableDictionary(_ => (object)_items); private static ImmutableDictionary<int, object> ToImmutableDictionary(Func<int, object> selector) => ImmutableDictionary<int, object>.Empty;", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items).Keys.ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items).Values.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items)[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).Remove(1)[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).Add(1, 1)[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).AddRange(new[] { KeyValuePair.Create(1, (object)1) })[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).AddRange(new[] { KeyValuePair.Create(1, (object)1) })[1];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, _items).Add(0, 1)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).WithComparers(EqualityComparer<int>.Default, equalValues).Add(0, 1).AddRange(new[] { KeyValuePair.Create(0, (object)_items) })[0];", false)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<object> equalValues) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).WithComparers(EqualityComparer<int>.Default, equalValues).AddRange(new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(0, (object)_items) }).Values.ToImmutableArray();", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items, EqualityComparer<int>.Default, equalValues).SetItem(0, 1)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items).SetItem(0, 1)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items).SetItems(new[] { KeyValuePair.Create(0, (object)1) }).Remove(0)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items)[0];", false)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<object> equalValues) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).AddRange(new[] { KeyValuePair.Create(0, (object)_items) }).Values.ToImmutableArray();", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Remove(0).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEnumerable<int> keys, IEqualityComparer<object> equalValues) => keys.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items)[0];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { EqualityComparer<object>.Default }.Select(comparer => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, comparer).Add(0, _items).SetItem(0, 1)[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<object> custom) => new[] { custom }.Select(comparer => ImmutableDictionary<int, object>.Empty.WithComparers(EqualityComparer<int>.Default, comparer).Add(0, _items).SetItem(0, 1)[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<object> equalValues) => new[] { new[] { 0 } }.Select(keys => keys.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items)[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { 0 } }.Select(keys => { keys[0] = 1; return keys.ToImmutableDictionary(k => k, _ => (object)1).Add(0, _items)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { 0 } }.Select(keys => { keys[0] = 1; return keys.AsEnumerable().ToImmutableDictionary(k => k, _ => (object)1).Add(0, _items)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<object> equalValues) => new[] { 0 }.Select(key => new[] { key }.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items)[0]).ToImmutableArray();", false)]
    [InlineData("public object Get(Func<int, int> selector) => new[] { 1 }.ToImmutableDictionary(selector, _ => (object)1).Add(0, _items)[0];", true)]
    [InlineData("public object Get(Func<int, int> selector) => new[] { 1 }.ToImmutableDictionary(key => selector(key), _ => (object)1).Add(0, _items)[0];", true)]
    [InlineData("public object Get(bool first) => new[] { 1 }.ToImmutableDictionary(key => first ? key : 2, _ => (object)1).Add(1, _items)[1];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { 0 } }.Select(keys => { Mutate(keys); return keys.ToImmutableDictionary(k => k, _ => (object)1).Add(0, _items)[0]; }).ToImmutableArray(); private static void Mutate(int[] keys) => keys[0] = 1;", true)]
    [InlineData("public ImmutableArray<object> Get(int captured) => new[] { 0 }.Select(outer => new[] { captured }.ToImmutableDictionary(_ => 0, _ => (object)1).Add(0, _items)[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object?[] { null }.Select(input => new[] { input }.ToImmutableDictionary(_ => 0, _ => (object)1).Add(0, _items)[0]).ToImmutableArray();", false)]
    [InlineData("public object Get(int key) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Remove(key).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEnumerable<int> keys) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).RemoveRange(keys).Add(0, _items)[0];", true)]
    [InlineData("public object Get(int key) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).RemoveRange(new[] { 1, key }).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).RemoveRange(new[] { 1 }).Add(0, _items)[0];", false)]
    [InlineData("public object Get(int key, IEqualityComparer<object> equalValues) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items).Remove(key)[0];", false)]
    [InlineData("public object Get(int key) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).Add(0, 1).Remove(key).Add(0, _items)[0];", true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key).Add(0, _items)[0];", true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key).SetItem(0, 2).Add(0, _items)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, _items).Remove(key).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key).Add(0, _items).Add(0, 1)[0];", true)]
    [InlineData("public object Get(int key) => new Dictionary<int, object>(ImmutableDictionary<int, object>.Empty.Add(0, 1).Remove(key))[0];", false)]
    [InlineData("public object Get() => new[] { new[] { 0 } }.SelectMany(keys => { keys[0] = 1; return keys; }).ToImmutableDictionary(k => k, _ => (object)1).Add(0, _items)[0];", true)]
    [InlineData("public object Get(int earlier, int removed) => ImmutableDictionary<int, object>.Empty.Add(earlier, _items).SetItem(0, 1).Remove(removed).Add(0, 2)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => new List<int>(capacity: 1) { 0 }.ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items)[0];", false)]
    [InlineData("public object Get() => new List<int>(new[] { new[] { 0 } }.SelectMany(keys => { keys[0] = 1; return keys; })).ToImmutableDictionary(k => k, _ => (object)1).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<object> equalValues) => ((int[])[0]).ToImmutableDictionary(k => k, _ => (object)1, EqualityComparer<int>.Default, equalValues).Add(0, _items)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<int> comparer, int key) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Add(0, 1).Remove(key).WithComparers(EqualityComparer<int>.Default).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Add(0, 1).Remove(0).WithComparers(EqualityComparer<int>.Default).Add(0, _items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => ImmutableDictionary<int, object>.Empty.WithComparers(comparer).Add(0, 1).RemoveRange(Array.Empty<int>()).WithComparers(EqualityComparer<int>.Default).Add(0, _items)[0];", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _custom).SetItem(0, 1)[0]; private readonly EqualList _custom = [];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new DerivedList()).SetItems(new[] { KeyValuePair.Create(0, (object)1) })[0]; private class EqualList : List<Id> { public override bool Equals(object? other) => true; public override int GetHashCode() => 0; } private sealed class DerivedList : EqualList;", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.SetItems(new[] { KeyValuePair.Create(0, (object)new EqualList()), KeyValuePair.Create(0, (object)1) })[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).AddRange(new[] { KeyValuePair.Create(0, (object)new EqualList()) }).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new DerivedList()).SetItem(0, 1)[0]; private class HiddenList : List<Id> { public new virtual bool Equals(object? other) => true; } private sealed class DerivedList : HiddenList { public override bool Equals(object? other) => true; }", false)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, new EqualList()).SetItem(key, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(key, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new Id[1]).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).Add(0, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).SetItem(0, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).SetItems(new[] { KeyValuePair.Create(0, (object)new EqualList()) }).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).WithComparers(EqualityComparer<int>.Default).Add(1, new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, false)]
    [InlineData("public object Get(IEnumerable<KeyValuePair<int, object>> opaque) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).AddRange(opaque).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get() => new object[] { new EqualList() }.ToImmutableDictionary(_ => 0).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get(IEnumerable<object> opaque) => opaque.ToImmutableDictionary(_ => 0).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get() => new[] { 1 }.ToImmutableDictionary(k => k, _ => (object)new EqualList()).SetItem(0, 1)[0];" + EqualListDeclaration, false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)new EqualList()).Remove(0).SetItem(0, _items).SetItem(0, 1)[0];" + EqualListDeclaration, false)]
    [InlineData("public object Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).Add(0, new EqualList()).RemoveRange(new[] { 0 }).SetItem(0, _items).SetItem(0, 1)[0];" + EqualListDeclaration, false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new EqualList()).Add(1, 1).SetItem(0, 2).ToImmutableDictionary()[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get(int key) => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, 1).Remove(key).ToImmutableDictionary()[0];", true)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, _items).Add(1, 1).ToImmutableDictionary()[1];", false)]
    [InlineData("public object Get(int removed) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)new EqualList()).Remove(removed).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)new EqualList()).Remove(1).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get(int written) => Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).Add(0, new EqualList()).Remove(0).SetItem(written, 1)[written];" + EqualListDeclaration, false)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)new EqualList(), comparer).Remove(1).SetItem(0, 1)[0];" + EqualListDeclaration, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, IValue>.Empty.Add(0, new TypedEqualList()).SetItem(0, new SafeValue())[0];" + TypedEqualityDeclarations, true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (IValue)new TypedEqualList()).SetItem(0, new SafeValue())[0];" + TypedEqualityDeclarations, true)]
    [InlineData("public object Get() => ImmutableDictionary<int, IValue>.Empty.SetItems(new[] { KeyValuePair.Create(0, (IValue)new TypedEqualList()), KeyValuePair.Create(0, (IValue)new SafeValue()) })[0];" + TypedEqualityDeclarations, true)]
    [InlineData("public object? Get() => ImmutableDictionary<int, IValue?>.Empty.Add(0, new TypedEqualList()).SetItem(0, null)[0];" + TypedEqualityDeclarations, false)]
    [InlineData("public object Get() => ImmutableDictionary<int, object>.Empty.Add(0, new TypedEqualList()).SetItem(0, new SafeValue())[0];" + TypedEqualityDeclarations, false)]
    [InlineData("public object Get() => ImmutableDictionary<int, IOtherValue>.Empty.Add(0, new OtherList()).SetItem(0, new OtherValue())[0]; public interface IOtherValue : IEquatable<int>; private sealed class OtherList : List<Id>, IOtherValue { public bool Equals(int other) => true; } private sealed class OtherValue : IOtherValue { public bool Equals(int other) => false; }", false)]
    [InlineData("public object Get() => ImmutableDictionary<int, ImmutableArray<object>>.Empty.Add(0, ImmutableArray.Create<object>(1)).SetItem(0, ImmutableArray<object>.Empty)[0];", false)]
    [InlineData("public ReadOnlyMemory<object> Get() => ImmutableDictionary<int, ReadOnlyMemory<object>>.Empty.Add(0, new ReadOnlyMemory<object>(new object[] { 1 })).SetItem(0, ReadOnlyMemory<object>.Empty)[0];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Clear().Add(0, _items).Values;", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).Add(1, 1)[1];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(1, _items)[1];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(key => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(1, _items)[key]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 1 }.Select(key => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(1, _items)[key]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 1 }.Select(key => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(key, _items)[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 1 }.Select(key => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(key, _items)[1]).ToImmutableArray();", true)]
    [InlineData("public object Get(int key) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(key, _items)[key];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).WithComparers(comparer).Add(1, _items)[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(1, _items).Remove(1)[1];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).Remove(0).Add(0, 1)[0];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).SetItem(0, 1)[0];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).SetItems(new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(0, (object)1) })[0];", false)]
    [InlineData("public object Get(IEnumerable<KeyValuePair<int, object>> updates) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).SetItems(updates)[0];", true)]
    [InlineData("public object Get(KeyValuePair<int, object> pair) => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).SetItems(new[] { KeyValuePair.Create(0, (object)_items), pair })[0];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, (object)1); return Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).SetItems(pairs)[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(pairs[0].Key, (object)1); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create((object)_items, 0) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(pairs[0].Key, 1); return ImmutableDictionary<object, int>.Empty.SetItems(pairs).Keys.ToImmutableArray(); }).SelectMany(keys => keys).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { new KeyBox(1) } }.Select(keys => { keys[0] = new KeyBox(keys[0].Key); return new[] { 0 }.ToImmutableDictionary(k => new KeyBox(k), _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray(); private sealed record KeyBox(int Key);", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, (object)_items); pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(1, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[1].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<int, object>[] other) => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, other[0].Value); return ImmutableDictionary<int, object>.Empty.SetItems(pairs)[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, (object)_items); return Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool replace) => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { if (replace) pairs[0] = KeyValuePair.Create(0, (object)1); return Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Action<KeyValuePair<int, object>[]> update) => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { update(pairs); return Array.Empty<int>().ToImmutableDictionary(k => k, _ => (object)1).SetItems(pairs)[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, (object)1); return pairs.ToFrozenDictionary()[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)1).Add(1, _items).Values.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(k => (object)k, k => k).Add(_items, 0).Keys.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<int>().ToImmutableDictionary(_ => new RecordBox(1), value => value).Add(new RecordBox(_items), 0).Keys.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<int>().ToImmutableDictionary(k => k, _ => new RecordBox(1)).Add(0, new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, RecordBox> selector) => new[] { 0 }.ToImmutableDictionary(k => k, selector).Add(1, new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).Remove(0)[0];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(new[] { 1, 2 })[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(new[] { 0, 1 })[0];", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 1 } }.Select(keys => { keys[0] = 0; return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => { keys[0]++; return new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => { keys[0] += 1; return new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => { if (keys[0] == 1) return ImmutableArray<object>.Empty; return new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0, 1 } }.Select(keys => { (keys[0], keys[1]) = (1, 2); return new[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 1 } }.Select(keys => { keys[0] = 0; int value; value = keys[0]; return new[] { 1 }.ToImmutableDictionary(k => k, _ => (object)value).Add(0, _items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 0 } }.Select(keys => { keys[0] ??= 1; return new object[] { 0 }.ToImmutableDictionary(k => k, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).RemoveRange(keys).Values.ToImmutableArray()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new List<int> { 1 } }.Select(keys => { var alias = keys; alias[0] = 0; return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).RemoveRange(alias).Values.ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => { RemoveRange(keys); return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray(); private static void RemoveRange(int[] keys) => keys[0] = 1;", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => { keys[0] = 1; return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(bool replace) => new[] { new[] { 0 } }.Select(keys => { if (replace) keys[0] = 1; return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(int index) => new[] { new[] { 0, 1 } }.Select(keys => { keys[index] = 1; return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 0 } }.Select(keys => { Change(keys); return new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray(); }).ToImmutableArray(); private static void Change(int[] keys) => keys[0] = 1;", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 1 } }.Select(keys => { keys[0] = 0; return keys; }).Select(keys => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new[] { 1 } }.Select(keys => { keys[0] = 0; return keys; }).Select(keys => keys).Select(keys => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).RemoveRange(keys).Values.ToImmutableArray()).ToImmutableArray();", false)]
    [InlineData("public object Get(int removed) => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).Remove(removed)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).WithComparers(comparer).Remove(1)[0];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).Remove(1).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).Remove(0).Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).RemoveRange(new[] { 0 }).Values.ToImmutableArray<object>();", false)]
    [InlineData("public ImmutableArray<object> Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).WithComparers(comparer).Remove(1).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).WithComparers(EqualityComparer<int>.Default)[0];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).WithComparers(EqualityComparer<int>.Default)[1];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items.AsReadOnly()).WithComparers(EqualityComparer<int>.Default)[0];", false)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).WithComparers(comparer)[1];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).WithComparers(comparer).WithComparers(EqualityComparer<int>.Default)[1];", true)]
    [InlineData("public object Get() => new[] { \"a\" }.ToImmutableSortedDictionary(key => key, _ => (object)_items).WithComparers(StringComparer.OrdinalIgnoreCase)[\"A\"];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items).WithComparers(EqualityComparer<int>.Default).Values.ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).WithComparers(EqualityComparer<int>.Default).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(key => key, _ => new RecordBox(_items.AsReadOnly())).WithComparers(EqualityComparer<int>.Default).Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.ToImmutableDictionary(_ => new RecordBox(_items), value => value).Keys.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new RecordBox(_items) }.ToImmutableDictionary(_ => 0).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> keys) => keys.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableHashSet<int>.Empty.ToImmutableDictionary(key => key, _ => new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool include) => new[] { 0 }.Where(_ => include).ToImmutableDictionary(key => key, _ => new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, RecordBox> selector) => new[] { 0 }.ToImmutableDictionary(key => key, selector).Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, RecordBox> selector) => new[] { 0 }.ToImmutableDictionary(selector, value => value).Keys.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { true, false }.ToFrozenDictionary(_ => 0, include => new RecordBox(include ? _items : 1)).Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableDictionary<int, RecordBox>.Empty.Add(0, new RecordBox(_items)).Values.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Dictionary<int, RecordBox> source) => source.Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("private static IEnumerable<RecordBox> Values => Array.Empty<RecordBox>(); public ImmutableArray<object> Get() => Values.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("private static IEnumerable<RecordBox> Boxes => Array.Empty<RecordBox>(); public ImmutableArray<object> Get() => Boxes.Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public object Get() => new ComparerFactory().WithComparers()[0]; private sealed class ComparerFactory { public ImmutableDictionary<int, object> WithComparers() => ImmutableDictionary<int, object>.Empty; }", false)]
    [InlineData("public object Get() => WithComparers()[0]; private static ImmutableDictionary<int, object> WithComparers() => ImmutableDictionary<int, object>.Empty;", false)]
    [InlineData("public object Get(object key) => new[] { key }.ToImmutableDictionary(value => value, _ => (object)_items)[0];", true)]
    [InlineData("public object Get() => new object[] { 0L }.ToImmutableDictionary(value => value, _ => (object)_items)[0];", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.ToImmutableDictionary(_ => 0).Values.OfType<object>().ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { false, true }.ToImmutableDictionary(value => value, value => value ? (object)_items : 1)[false];", false)]
    [InlineData("public object Get(int key) => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items)[key];", true)]
    [InlineData("public object Get(Func<int, int> key) => new[] { 0 }.ToImmutableDictionary(key, _ => (object)_items)[0];", true)]
    [InlineData("public object Get(IEqualityComparer<int> comparer) => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items, comparer)[1];", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items, null)[1];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableDictionary(value => value, _ => (object)_items, EqualityComparer<int>.Default)[1];", false)]
    [InlineData("public object Get() => new[] { 0 }.ToFrozenDictionary(value => value, _ => (object)_items)[0];", true)]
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
    [InlineData("public object Get() => new[] { false, true }.ToFrozenDictionary(_ => 0, value => value ? (object)1 : _items)[0];", false)]
    [InlineData("public object Get() => new[] { true, false }.ToFrozenDictionary(_ => 0, value => value ? (object)1 : _items)[0];", false)]
    [InlineData("public object Get() => new[] { true, false }.ToFrozenDictionary(value => value, value => value ? (object)1 : _items)[false];", true)]
    [InlineData("public object Get() => new object[] { _items, new object() }.ToFrozenDictionary(_ => 0)[0];", false)]
    [InlineData("public FrozenDictionary<int, object> Get() => new[] { false, true }.ToFrozenDictionary(_ => 0, value => value ? (object)1 : _items);", false)]
    [InlineData("public FrozenDictionary<int, object> Get(Func<bool, int> key) => new[] { false, true }.ToFrozenDictionary(key, value => value ? (object)1 : _items);", true)]
    [InlineData("public FrozenDictionary<int, object> Get(int key) => new[] { false, true }.ToFrozenDictionary(_ => key, value => value ? (object)1 : _items);", true)]
    [InlineData("public FrozenDictionary<int, object> Get(bool choose) => new[] { false, true }.ToFrozenDictionary(_ => choose ? 0 : 1, value => value ? (object)1 : _items);", true)]
    [InlineData("public FrozenDictionary<int, object> Get(IEnumerable<bool> source) => source.ToFrozenDictionary(_ => 0, value => value ? (object)1 : _items);", true)]
    [InlineData("public FrozenDictionary<int, object> Get(IEqualityComparer<int> comparer) => new[] { false, true }.ToFrozenDictionary(_ => 0, value => value ? (object)1 : _items, comparer);", true)]
    [InlineData("public object Get() => new[] { 0 }.ToImmutableSortedDictionary(value => value, _ => (object)_items)[0];", true)]
    [InlineData("public object Get() => new object[] { _items }.ToImmutableDictionary(_ => 0)[0];", true)]
    [InlineData("public object Get() => new object[] { _items }.ToImmutableDictionary(_ => 0)[1];", false)]
    [InlineData("public ReadOnlyMemory<RecordBox> Get() => new[] { new RecordBox(_items) };", true)]
    [InlineData("public ReadOnlyMemory<RecordBox> Get() => new[] { new RecordBox(_items.AsReadOnly()) };", false)]
    [InlineData("public ReadOnlySpan<RecordBox> Get() => new[] { new RecordBox(_items) };", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { ((object)_items, 0) }.Select(pair => pair.Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)_items) }.Select(pair => (object)pair.Item1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { ((object)_items, 0) }.Select(pair => pair.Item1).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new RecordBox(_items) }.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new { Value = (object)_items } }.Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { Tuple.Create((object)_items, 0) }.Select(pair => pair.Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { KeyValuePair.Create((object)_items, 0) }.Select(pair => pair.Key).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items } }.Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items } }.Select(values => values[0]).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => values[0]).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(List<Id>[] values) => new[] { 0 }.Select(_ => (object)values[0]).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get(List<Id>[] values) => new[] { 0 }.Select(_ => (object)values[0]).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Values.ToImmutableArray(); private static IEnumerable<object> Values => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { (object)_items, 0 }.ToArray() }.Select(values => values[1]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<RecordBox> Get() => new[] { new RecordBox(_items) }.Select(box => box with { }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<RecordBox> Get() => new[] { new RecordBox(_items) }.Select(box => box with { Value = 1 }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<RecordBox> Get() => new[] { new RecordBox(_items.AsReadOnly()) }.Select(box => box with { }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new { Value = (object)_items } }.Select(box => (object)(box with { })).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new { Value = (object)_items } }.Select(box => (object)(box with { Value = 1 })).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { ImmutableDictionary<int, object>.Empty.Add(0, _items) }.Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items) }.Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { 0 }.ToImmutableDictionary(key => key, _ => (object)_items) }.SelectMany(values => values.Values).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new ReadOnlyMemory<object>(new object[] { _items }) }.Select(values => values.Span[0]).ToImmutableArray();", true)]
    [InlineData("public object Get() => ((object[])new List<Id>[] { _items })[0];", true)]
    [InlineData("public object Get() => ((object[])new List<Id>[] { _items })[1];", false)]
    [InlineData("public object Get() => ((object[])(object)new List<Id>[] { _items })[0];", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<Id>[] { _items } }.Select(values => ((object[])values)[0]).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 1 }.Select(index => new List<object> { _items, 1 }[index]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(index => new List<object> { _items, 1 }[index]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 1 }.Select(index => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Span[index]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new RecordBox(_items) }.Select(box => box).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new RecordBox(_items.AsReadOnly()) }.Select(box => box).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { ((object)_items, 0) }.Select(pair => pair).Select(pair => pair.Item1).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => new RecordBox(_items)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items.AsReadOnly() }.Select(value => new RecordBox(value)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Select(box => box with { Value = 1 }).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Select(box => box with { }).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => (Value: value, Other: 0)).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new { Value = value }).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new object[] { value }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Select(box => box.Value).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Select(box => box.Value).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items.AsReadOnly(), _items }.Select(value => new RecordBox(value)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).Last();", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).First();", true)]
    [InlineData("public object Get() => new object[] { 1, _items }.Select(value => new RecordBox(value)).Select(box => box.Value).Last();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).ElementAt(1);", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).ElementAt(^2);", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).Single();", false)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => new RecordBox(value)).Select(box => box.Value).Single();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).ToArray()[1];", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).ToList()[0];", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).ToList()[1];", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items, 1 }.Select(value => new RecordBox(value)).Select(box => box.Value).ToArray()[0] }.OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new ReadOnlyMemory<object>(new object[] { _items, 1 }).Span.ToArray().Skip(1).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Where(_ => true).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Where(_ => false).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool flag) => new object[] { _items }.Select(value => new RecordBox(value)).Where(_ => flag).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool flag) => new object[] { _items }.Select(value => new RecordBox(value)).Where(_ => { if (flag) return false; return true; }).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<RecordBox, bool> predicate) => new object[] { _items }.Select(value => new RecordBox(value)).Where(predicate).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false, true }.Where(flag => flag).Select(flag => flag ? (object)0 : _items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => source.Where(_ => false).Select(_ => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => source.Where(_ => false).Select(value => value).Select(_ => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source, Func<int, bool> predicate) => source.Where(predicate).Select(_ => (object)_items).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Where(_ => true).Select(box => box.Value).Last();", false)]
    [InlineData("public object Get(Func<RecordBox, bool> predicate) => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Where(predicate).Select(box => box.Value).Last();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Skip(1).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Take(1).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int count) => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Skip(count).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<RecordBox, bool> predicate) => new object[] { 1, _items }.Select(value => new RecordBox(value)).Where(predicate).Skip(1).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get(int count) => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Skip(count).Select(box => box.Value).First();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).Reverse().Select(box => box.Value).First();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).AsEnumerable().ToList().Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => (object)new RecordBox(value)).OfType<RecordBox>().Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => (object)new RecordBox(value)).OfType<int>().Select(_ => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items, 1 }.OfType<int>().Select(value => (object)value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, 2).Skip(2).Select(value => value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, 2).Take(1).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, 2).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, int.MaxValue).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int count) => Enumerable.Repeat((object)_items, count).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items.AsReadOnly(), 2).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, 0).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, 4).Skip(2).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat((object)_items, 4).Skip(4).Select(item => new RecordBox(item)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat(new RecordBox(1), 2).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat(new RecordBox(1), 3).Skip(1).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat(new RecordBox(1), 0).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int count) => Enumerable.Repeat(new RecordBox(1), count).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Enumerable.Repeat(new RecordBox(_items), 2).DefaultIfEmpty().Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object? Get(IEnumerable<object> source) => source.Take(0).Select(_ => (object)_items).FirstOrDefault();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Distinct().Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => new RecordBox(value)).Distinct().Select(box => box.Value).Single();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.Select(value => new RecordBox(value)).Distinct().Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { 1, _items }.Select(value => new RecordBox(value)).Distinct().Select(box => box.Value).First();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.Select(value => new RecordBox(value)).DistinctBy(_ => 0).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { _items, 1 }.Select(value => new RecordBox(value)).DistinctBy(_ => 0).Select(box => box.Value).Single();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<RecordBox, int> key, IEqualityComparer<int> comparer) => new object[] { 1, _items }.Select(value => new RecordBox(value)).DistinctBy(key, comparer).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<RecordBox, bool> predicate) => new object[] { 1, _items }.Select(value => new RecordBox(value)).Where(predicate).DistinctBy(_ => 0).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1, _items }.Select(value => new RecordBox(value)).OrderBy(_ => 0).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => new RecordBox(value)).OrderBy(_ => 0).Select(box => box.Value).Single();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Select(value => new RecordBox(value)).Append(new RecordBox(1)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.Append(1).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => new RecordBox(value)).Append(new RecordBox(1)).Select(box => box.Value).Last();", false)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => new RecordBox(value)).Prepend(new RecordBox(1)).Select(box => box.Value).First();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1 }.Select(value => new RecordBox(value)).Concat(new object[] { _items }.Select(value => new RecordBox(value))).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<RecordBox> source) => source.Append(new RecordBox(1)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<RecordBox> source) => new object[] { 1 }.Select(value => new RecordBox(value)).Concat(source).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public object Get() => new object[] { _items }.Select(value => new RecordBox(value)).DefaultIfEmpty(new RecordBox(1)).Select(box => box.Value).Single();", true)]
    [InlineData("public object Get() => Array.Empty<object>().Select(value => new RecordBox(value)).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).Single();", true)]
    [InlineData("public object Get() => Array.Empty<object>().Select(value => new RecordBox(value)).DefaultIfEmpty().Select(_ => (object)_items).Single();", true)]
    [InlineData("public object Get(Func<RecordBox, bool> predicate) => new object[] { 1 }.Select(value => new RecordBox(value)).Where(predicate).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).First();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<RecordBox, bool> predicate) => new object[] { 1 }.Select(value => new RecordBox(value)).Where(predicate).DefaultIfEmpty(new RecordBox(_items)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<RecordBox> source) => source.DefaultIfEmpty(new RecordBox(1)).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1 }.DefaultIfEmpty(_items).Select(value => value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<object>().DefaultIfEmpty(_items).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<object>().DefaultIfEmpty().Select(_ => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] ??= _items; return values; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] ??= _items; return (object)values; }).Select(values => ((object[])values)[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { null } }.Select(values => { values[0] ??= _items; return values; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; void Restore() => values[0] = _items; Restore(); return values; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; void Restore() => values[0] = _items; Restore(); return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; _ = values.Length; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; _ = values.LongLength; _ = values.Rank; _ = values.GetLength(0); _ = values.GetLongLength(0); _ = values.GetLowerBound(0); _ = values.GetUpperBound(0); return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { _items } }.Where(values => { values[0] = 1; return values.Count == 1; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; values.SetValue(_items, 0); return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; Restore((object[])values.SyncRoot); return values[0]; }).ToImmutableArray(); private void Restore(object[] values) => values[0] = _items;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] = _items; _ = values.Capacity; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] = _items; _ = ((IReadOnlyCollection<object>)values).Count; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { _items } }.Select(values => { values[0] = 1; values.Insert(0, _items); return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; Restore(ref values[0]); return values[0]; }).ToImmutableArray(); private void Restore(ref object value) => value = _items;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; Restore(ref values[0]); return values; }).Select(values => values[0]).ToImmutableArray(); private void Restore(ref object value) => value = _items;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { var alias = values; alias[0] = _items; return alias; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; return values; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { var alias = values; alias[0] = 1; return alias; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { var first = values; var alias = first; alias[0] = 1; return alias; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { _items } }.Where(values => { var alias = values; alias[0] = 1; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { var alias = values; alias[0] = 1; Restore(alias); return alias; }).Select(values => values[0]).ToImmutableArray(); private void Restore(object[] values) => values[0] = _items;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { var alias = values; alias[0] = 1; void Restore() => alias[0] = _items; Restore(); return alias; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool retain) => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return retain ? values : new object[] { 1 }; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool retain) => new[] { new object[] { 1 } }.Select(values => { if (retain) { values[0] = _items; return new object[] { 1 }; } return values; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values; }).Select(values => { values[0] = 1; return values; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => { var alias = values; return alias; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; alias[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select((values, index) => { var alias = values; index = 0; alias[index] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; values = new object[] { 1 }; alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { var first = values; var alias = first; alias[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; values[0] = _items; return alias[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 0 } }.Select(values => { var alias = values; return alias[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 0 } }.Select(values => { var alias = values; alias[0] = 1; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = new object[1]; alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; alias = new object[1]; alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { object[] alias; alias = new object[1]; alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; (alias, _) = (new object[1], 0); alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; Reassign(ref alias); alias[0] = _items; return values[0]; }).ToImmutableArray(); private static void Reassign(ref object[] values) => values = new object[1];", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; ref var holder = ref alias; holder = new object[1]; alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(object[] other) => new[] { new object[] { 1 } }.Select(values => { ref var alias = ref other; alias[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public object Get() { var other = new object[] { 1 }; return other[0]; }", false)]
    [InlineData("public ImmutableArray<object> Get() { var other = new object[1]; return new[] { new object[] { 1 } }.Select(values => { other[0] = _items; var index = 0; return values[index]; }).ToImmutableArray(); }", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { _items, 0 } }.Select(values => { values[0] = 1; values[1] = 2; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool update) => new[] { new List<object> { 1 } }.Select(values => { if (update) values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1, 2 } }.Select(values => { values[1] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] = _items.AsReadOnly(); return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] = _items; return values[0]; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] = _items; return values[0]; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(List<IReadOnlyCollection<Id>> input) => new[] { 0 }.Select(_ => (object)input[0]).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<string> Get(List<IReadOnlyCollection<Id>> input) => new[] { 0 }.Select(_ => (object)input[0]).OfType<string>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(List<object> input) => new[] { 0 }.Select(_ => input[0]).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var other = new Dictionary<int, object>(); other[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var other = new WritableBox(); other.Value = _items; return values[0]; }).ToImmutableArray(); private sealed class WritableBox { public object? Value { get; set; } }", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 0 } }.Select(values => { values[0] = 1; values[1] = 2; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 0 } }.Select(values => { values[0] = values[1] = _items; values[1] = 1; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { _items, null } }.Select(values => { values[0] = values[1] ??= _items; values[1] = 1; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 1 } }.Select(values => { values[0] = values[1] ??= _items; values[1] = 2; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 1 } }.Select(values => { static void Update(object[] other) => other[1] = 2; values[0] = values[1] ??= _items; values[1] = 2; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, _items } }.Select(values => { values[0] = values[1] ??= 1; values[1] = 2; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object?[] { 1, null } }.Select(values => { values[0] = values[1] ??= _items; values[1] = 1; return values[0]; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1, null } }.Select(values => { values[0] = values[1] ??= _items; values[1] = 1; return values[0]; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 0 } }.Select(values => { values[0] = values[1] = _items.AsReadOnly(); values[1] = 1; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { 0, 0 } }.Select(values => { values[0] = values[1] = _items; return values[0]; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, 0 } }.Select(values => { values[0] = values[1] = _items; return values[0]; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool flag) => new[] { new object[] { _items } }.Select(values => { if (flag) values[0] = 1; else values[0] = 2; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool flag) => new[] { new object[] { _items, 0 } }.Select(values => { if (flag) values[0] = 1; else values[1] = 2; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new IReadOnlyCollection<Id>[] { _items } }.Select(values => { values[0] = _items.AsReadOnly(); return (object)values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(int index) => new[] { new object[] { 1, 2 } }.Select(values => { values[index] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int index) => new[] { new object[] { _items, 2 } }.Select(values => { values[index] = 1; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int index) => new[] { new object[] { 1, 2 } }.Select(values => { values[0] = _items; return values[index]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool update) => new[] { new object[] { 1 } }.Select(values => { if (update) values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool update) => new[] { new object[] { 1 } }.Select(values => { if (update) { values[0] = _items; return 1; } return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool update) => new[] { new object[] { 1 } }.Select(values => { if (update) { values[0] = _items; goto Read; } return 1; Read: return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { if (false) values[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; if (false) return values[0]; return 1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool repeat) => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; while (repeat) { repeat = false; } return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { try { values[0] = _items; throw new InvalidOperationException(); } catch (InvalidOperationException) { return values[0]; } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values[0]; })).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { new RecordBox(_items) }).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.SelectMany(value => new[] { new RecordBox(value) }).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.SelectMany(_ => new[] { 0 }, (value, _) => new RecordBox(value)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public object Get() => new object[] { _items, 1 }.SelectMany(_ => new[] { 0 }, (value, _) => new RecordBox(value)).Select(box => box.Value).Last();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { new RecordBox(_items.AsReadOnly()) }).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool condition) => new[] { 0 }.SelectMany(_ => condition ? new[] { new RecordBox(_items) } : Array.Empty<RecordBox>()).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool condition) => new object[] { _items }.SelectMany(_ => new[] { 0 }, (value, _) => condition ? new RecordBox(value) : new RecordBox(1)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<RecordBox> input) => new[] { 0 }.SelectMany(_ => input).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, RecordBox> result) => new[] { 0 }.SelectMany(_ => new[] { 0 }, result).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { for (var i = 0; i < 2; i++) { if (i == 1) return values[0]; values[0] = _items; } return 1; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { for (var i = 0; i < 2; i++) { if (i == 1) return values[0]; values[0] = _items; values[0] = 1; } return 1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool erase) => new[] { new object[] { 1 } }.Select(values => { for (var i = 0; i < 2; i++) { if (i == 1) return values[0]; values[0] = _items; if (erase) values[0] = 1; } return 1; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1, 2 } }.Select(values => { for (var i = 0; i < 2; i++) { if (i == 1) return values[0]; values[0] = _items; values[1] = 1; } return 1; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object[] other) => new[] { new object[] { 1 } }.Select(values => { values = other; values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object[] values) => new[] { 0 }.Select(_ => { values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1, _items } }.Select(values => { for (var i = 0; i < 2; i++) { if (i == 1) return values[0]; values[0] = values[1]; values[1] = values[0]; } return 1; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(_ => true).Select(values => { values[0] = _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { _items } }.Where(values => { values[0] = null; values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => true).Where(values => { values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { null } }.Where(values => true).Where(values => true).Where(values => { values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { 1 } }.Where(values => { values[0] = null; return true; }).Where(values => { values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = 2; values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { null } }.Where(values => { values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new List<object?> { null } }.Where(values => { values[0] ??= _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1, null } }.Where(values => { values[1] = _items; values[0] ??= _items; return true; }).Select(values => values[0]!).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<string> Get() => new[] { new[] { \"a\" } }.Where(values => { values[0] += \"b\"; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Where(values => { var alias = values; alias[0] = _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items.AsReadOnly(); return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1, 2 } }.Where(values => { values[1] = _items; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool discard) => new[] { new object[] { 1 } }.Where(values => { if (discard) { values[0] = _items; return false; } return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool retain) => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return retain; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; values[0] = 1; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => { values[0] = 1; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => values[0]).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => values).Select(values => values[0]).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => values).Select(values => values).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Where(values => { values[0] = 1; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Where(values => { values[0] = 1; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool replace) => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Where(values => { if (replace) values[0] = 1; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool replace) => new[] { new object[] { _items } }.Where(values => { if (replace) values[0] = 1; else values[0] = 2; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool replace) => new[] { new object[] { 1 } }.Where(values => { if (replace) values[0] = 1; else values[0] = _items; return true; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => values).Where(values => { values[0] = 1; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Where(values => { try { values[0] = 1; return true; } catch (InvalidOperationException) { return true; } }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { try { return values; } finally { values[0] = _items; } }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; return values.ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.AsEnumerable().ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.Cast<object>().AsEnumerable().Reverse().ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = 1; return values.AsEnumerable().ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.Distinct().ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { _items, _items } }.Select(values => { values[0] = 1; return values.DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; return values.AsEnumerable().DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; return values.Cast<object>().Reverse().DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; return values.Reverse().Reverse().DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(IEqualityComparer<int> comparer) => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; return values.DistinctBy(_ => 0, comparer).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(Action<object[]> mutate) => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; mutate(values); return values.DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return Reverse(values).DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray(); private static IEnumerable<object> Reverse(object[] values) => [1];", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.AsEnumerable().First(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 1 } }.Select(values => { values[0] = 1; return values.DistinctBy(_ => 0).First(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1, 2 } }.Select(values => { values[1] = _items; return values.Reverse().DistinctBy(_ => 0).First(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool mutate) => new[] { new object[] { 1 } }.Select(values => { if (mutate) values[0] = _items; return values.AsEnumerable().DistinctBy(_ => 0).First(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Action<object[]> mutate) => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; mutate(values); return values.DistinctBy(_ => 0).First(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(Func<object, int> key, bool update) => new[] { new object[] { 1, 2 } }.Select(values => { if (update) values[1] = _items; return values.DistinctBy(key).Select(value => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.DistinctBy(_ => 0).Select(value => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { _items, _items } }.Select(values => { values[0] = 1; return values.DistinctBy(_ => 0).Select(value => value).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.AsEnumerable().Select(value => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableDictionary<int, object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.DistinctBy(_ => 0).ToImmutableDictionary(_ => 0, value => value); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values.SelectMany(value => new[] { value }, (_, value) => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.SelectMany(values => { values[0] = _items; return values; }).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 1 } }.SelectMany(values => { values[0] = 1; return values; }).Select(value => value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.SelectMany(values => { var alias = values; alias[0] = _items; return alias; }, (_, value) => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.SelectMany(values => { try { return values; } finally { values[0] = _items; } }).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.SelectMany(values => { try { return values; } finally { values[0] = _items; } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { 1 } }.SelectMany(values => { values[0] = _items; return values; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.SelectMany(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return pairs; }).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.SelectMany(pairs => { pairs[0] = KeyValuePair.Create(pairs[0].Key, (object)1); return pairs; }).Select(pair => pair.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1) } }.SelectMany(pairs => { pairs[0] = KeyValuePair.Create(0, (object)_items); pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return pairs; }).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(pairs[0].Key, (object)1); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.Where(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[0].Value); return true; }).SelectMany(pairs => pairs).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = values[0] is null ? 1 : 2; return values; }).SelectMany(values => values).Select(value => value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = values[0] is null ? (object)1 : 2; return values; }).SelectMany(values => values).Select(value => value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items) } }.SelectMany(pairs => { pairs[0] = KeyValuePair.Create(0, (object)(pairs[0].Value is null ? 1 : 2)); return pairs; }).Select(pair => pair.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool keep) => new[] { new object[] { _items } }.Select(values => { values[0] = keep ? values[0] : 1; return values; }).SelectMany(values => values).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] = values[0] is object captured ? captured : 1; return values; }).SelectMany(values => values).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { object captured; values[0] = (captured = values[0]) is null ? 1 : captured; return values; }).SelectMany(values => values).Select(value => value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 1 } }.Select(values => { values[0] = values[1]; return values; }).SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { _items, 1 } }.Select(values => { values[0] = values[1]; return values; }).SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1, _items } }.Select(values => { values[0] = values[1]; values[1] = 1; return values; }).SelectMany(values => values).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1), KeyValuePair.Create(1, (object)_items) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(0, pairs[1].Value); pairs[1] = KeyValuePair.Create(1, (object)2); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create((object)1, 0), KeyValuePair.Create((object)_items, 1) } }.Select(pairs => { pairs[0] = KeyValuePair.Create(pairs[1].Key, 0); pairs[1] = KeyValuePair.Create((object)2, 1); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Key).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<int, List<Id>> pair) => new[] { new[] { pair } }.Select(pairs => (object)pairs[0].Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<int, object> pair) => new[] { new[] { pair } }.Select(pairs => pairs[0].Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(KeyValuePair<int, List<Id>> pair) => new[] { new[] { pair } }.Select(pairs => (object)pairs[0].Value).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get(KeyValuePair<int, List<Id>> pair) => new[] { new[] { pair } }.Select(pairs => (object)pairs[0].Value).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 1 } }.Select(values => { values[1] = 2; values[0] = values[1]; return values; }).SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object?> Get() => new[] { new object?[] { _items, null } }.Select(values => { values[0] = values[1]; return values; }).SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object> source) => new[] { new List<object>(source) }.Select(values => { values[0] = values[1]; return values; }).SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new CustomList { 1, 2 } }.Select(values => { values[0] = values[1]; return values; }).SelectMany(values => values).ToImmutableArray(); private sealed class CustomList : List<object>;", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { var captured = values[0]; values[0] = values[0] is null ? 1 : captured; return values; }).SelectMany(values => values).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 2 } }.Select(values => { var captured = values[1]; values[0] = values[0] is null ? 1 : captured; return values; }).SelectMany(values => values).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 2 } }.Select(values => { var captured = values[0]; var copy = captured; values[0] = 1; values[1] = copy; return values; }).SelectMany(values => values).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items, 2 } }.Select(values => { var captured = values[0]; var copy = captured; values[0] = 1; values[1] = copy; return values; }).SelectMany(values => values).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { _items, 2 } }.Select(values => { var captured = values[0]; var copy = captured; values[0] = 1; values[1] = copy; return values; }).SelectMany(values => values).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(1, (object)2) } }.Select(pairs => { var captured = pairs[0]; pairs[0] = KeyValuePair.Create(0, (object)1); pairs[1] = captured; return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(1, (object)2) } }.Select(pairs => { var captured = pairs[0].Value; pairs[0] = KeyValuePair.Create(0, (object)1); pairs[1] = KeyValuePair.Create(1, captured); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(1, (object)2) } }.Select(pairs => { var captured = pairs[0].Key; pairs[0] = KeyValuePair.Create(0, (object)1); pairs[1] = KeyValuePair.Create(1, (object)captured); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)_items), KeyValuePair.Create(1, (object)2) } }.Select(pairs => { var captured = pairs[0].Key; captured = 3; pairs[0] = KeyValuePair.Create(0, (object)1); pairs[1] = KeyValuePair.Create(1, (object)captured); return pairs; }).SelectMany(pairs => pairs).Select(pair => pair.Value).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); pair.Item2 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, (object, int))> Get() => new[] { 0 }.Select(_ => { var pair = (0, ((object)_items, 1)); pair.Item2.Item2 = 2; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, (object, int))> Get() => new[] { 0 }.Select(_ => { var pair = (0, ((object)_items, 1)); pair.Item2.Item1 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, (object, int))> Get() => new[] { 0 }.Select(_ => { var pair = (0, ((object)_items, 1)); pair.Item2 = (2, 3); return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); pair.Item2 = _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); pair.Item2 = _items; pair.Item2 = 2; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get(bool replace) => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); if (replace) pair.Item2 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); if (choose) pair.Item2 = 1; else pair.Item2 = 2; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (key: 0, value: (object)_items); pair.key = 1; return pair.value; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); pair.Item1 = 1; return (object)pair.Item1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); var key = 1; pair.Item1 = key; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); pair.Item2 = pair.Item2; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); try { pair.Item2 = 1; return pair; } finally { } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { pair.Item2 = _items; return pair; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)1) }.Select(pair => { try { pair.Item2 = _items; return pair.Item2; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { return pair; } finally { pair.Item2 = _items; } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { } finally { pair.Item2 = _items; } return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { (pair.Item1, pair.Item2) = (0, (object)_items); return pair; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get(bool replace) => new[] { (0, (object)1) }.Select(pair => { try { if (replace) pair.Item2 = _items; return pair; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { pair.Item2 = _items; pair.Item2 = 1; return pair; } finally { } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)_items) }.Select(pair => { try { pair.Item2 = _items; return pair; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get(IEnumerable<int> values) => new[] { (0, (object)1) }.Select(pair => { foreach (var value in values) { try { if (value > 0) return pair; } finally { pair.Item2 = _items; } } return (0, (object)1); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { for (var index = 0; index < 2; index++) { try { if (index != 0) return pair; } finally { pair.Item2 = _items; } } return (0, (object)1); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { var index = 0; while (index < 2) { try { if (index++ != 0) return pair; } finally { pair.Item2 = _items; } } return (0, (object)1); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { var index = 0; do { try { if (index++ != 0) return pair; } finally { pair.Item2 = _items; } } while (index < 2); return (0, (object)1); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get(IEnumerable<int> values) => new[] { (0, (object)1) }.Select(pair => { try { foreach (var value in values) { if (value > 0) return pair; } return (0, (object)1); } finally { pair.Item2 = _items; } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)_items) }.Select(pair => { try { pair.Item2 = pair.Item2; return pair; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { pair.Item2 = pair.Item2; return pair; } finally { } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)_items) }.Select(pair => { try { pair.Item1 = 1; return pair; } finally { } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { try { throw new InvalidOperationException(); } catch (InvalidOperationException) { pair.Item2 = _items; return pair; } }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); pair.Item1++; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); pair.Item1++; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, Holder)> Get() => new[] { 0 }.Select(_ => { var pair = (0, new Holder()); pair.Item2.Value = 1; return pair; }).ToImmutableArray(); public sealed class Holder { public object Value { get; set; } = 0; }", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); Action replace = () => pair.Item2 = 1; replace(); return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, (object, int))> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = (0, choose ? ((object)_items, 1) : ((object)_items, 2)); pair.Item2.Item1 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, (object, int))> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = (0, choose ? ((object)_items, 1) : ((object)1, 2)); pair.Item2.Item2 = 3; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, (object, int))> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = (0, ((object)1, 0)); pair.Item2 = choose ? ((object)_items, 1) : ((object)1, 2); pair.Item2.Item1 = 3; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (object)_items); original.Item2 = 1; var copy = original; copy.Item1 = 2; return copy; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (object)_items); var copy = original; original.Item2 = 1; copy.Item1 = 2; return copy; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (object)1); original.Item2 = _items; var copy = original; copy.Item1 = 2; return copy; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, ((object)_items, 0)); original.Item2.Item1 = 1; var copy = original.Item2; copy.Item2 = 2; return (copy.Item2, copy.Item1); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, (int, object))> Get() { var outside = (1, (object)2); return new[] { 0 }.Select(_ => { var pair = (0, outside); pair.Item1 = 1; return pair; }).ToImmutableArray(); }", false)]
    [InlineData("public ImmutableArray<(long, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (object)_items); (long, object) copy = original; copy.Item2 = 1; return copy; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(long, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (object)_items); (long, object) copy = original; copy.Item1 = 1; return copy; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(long, (long, object))> Get() => new[] { 0 }.Select(_ => { var original = (0, (0, (object)_items)); (long, (long, object)) copy = original; copy.Item2.Item2 = 1; return copy; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(long, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (0, (object)_items)); (long, object) copy = original; copy.Item2 = 1; return copy; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(long, object)> Get() => new[] { 0 }.Select(_ => { var original = (0, (0, (object)_items)); (long, object) copy = original; copy.Item1 = 1; return copy; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var original = (new Metric(0), (object)1); (int, object) copy = original; copy.Item2 = 2; return copy; }).ToImmutableArray(); public readonly record struct Metric(int Value) { public static implicit operator int(Metric metric) => metric.Value; }", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var original = (new Metric(0), (object)_items); (int, object) copy = original; copy.Item2 = 1; return copy; }).ToImmutableArray(); public readonly record struct Metric(int Value) { public static implicit operator int(Metric metric) => metric.Value; }", false)]
    [InlineData("public ImmutableArray<(List<Id>, object)> Get() => new[] { 0 }.Select(_ => { var original = (new CollectionSource(_items), (object)1); (List<Id>, object) copy = original; copy.Item2 = 2; return copy; }).ToImmutableArray(); public readonly record struct CollectionSource(List<Id> Items) { public static implicit operator List<Id>(CollectionSource source) => source.Items; }", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object?)1); pair.Item2 ??= _items; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= _items; pair.Item2 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object?)> Get(bool clear) => new[] { 0 }.Select(_ => { var pair = (0, (object?)1); if (clear) pair.Item2 = null; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= 1; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object?)> Get(object? value) => new[] { 0 }.Select(_ => { var pair = (0, value); pair.Item2 ??= 1; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object?)> Get(bool fill) => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); if (fill) pair.Item2 ??= 1; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get(bool fill) => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= fill ? (object)1 : null; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get(bool keep) => new[] { 0 }.Select(_ => { var pair = (0, keep ? (object?)_items : null); pair.Item2 ??= 1; pair.Item2 ??= 2; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= 1; pair.Item2 = null; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get(int fallback) => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= fallback; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object?)> Get(int? fallback) => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= fallback; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= choose ? 1 : 2; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object?)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = (0, (object?)null); pair.Item2 ??= choose ? null : (object)1; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(object?, object?)> Get() => new[] { 0 }.Select(_ => { var pair = ((object?)null, (object?)null); pair.Item1 ??= 1; pair.Item2 ??= _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, object>(0, _items); pair.Item2 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, object>(0, _items); pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, object>(0, _items) { Item2 = 1 }; pair.Item1 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, object> { Item2 = _items }; pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>> { Rest = new(_items) }; pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>> { Rest = new() { Item1 = _items } }; pair.Item8 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>>(0, 0, 0, 0, 0, 0, 0, new(_items)) { Rest = new((object)1) }; pair.Item1 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object>>(0, 0, 0, 0, 0, 0, 0, new(_items)); pair.Item8 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object?>> { Item1 = 1 }; pair.Item2 = 2; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object, int)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object, int>> { Rest = ((object)_items, 0) }; pair.Item9 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object, object)> Get(ValueTuple<object, object> rest) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object, object>> { Rest = rest }; pair.Item1 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, object>> { Rest = new[] { (0, (object)_items) }.First() }; pair.Item8 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, object)> source) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, object>> { Rest = source.First() }; pair.Item8 = 1; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)1); pair.Rest = new ValueTuple<object>(_items); return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)_items); pair.Rest = new ValueTuple<object>(1); return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)1); pair.Rest.Item1 = _items; return pair.Item8; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)_items); pair.Rest.Item1 = 1; return pair.Item8; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)1); pair.Item8 = _items; return pair.Rest.Item1; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)1); pair.Item8 = _items; return (object)pair.Rest; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, (object)1); (pair.Rest, _) = (new ValueTuple<object>(_items), 0); return pair.Item8; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, (0, 0, 0, 0, 0, 0, 0, (object)_items)); pair.Item2.Rest = new ValueTuple<object>(1); return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (object)1); pair.Rest.Rest.Item1 = _items; return pair.Item15; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var source = (0, 0, 0, 0, 0, 0, 0, _items.ToArray()); (int, int, int, int, int, int, int, ReadOnlyMemory<Id>) pair = source; pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, object>> { Rest = System.Threading.Tasks.Task.FromResult((0, (object)_items)).GetAwaiter().GetResult() }; pair.Item8 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, int, object)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, object>> { Rest = choose ? (1, (object)_items) : (2, (object)_items) }; pair.Item8 = 3; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, int, object)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, object>> { Rest = choose ? (1, (object)_items) : (2, (object)_items) }; pair.Item9 = 3; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, int, int)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, int>> { Rest = choose ? (_converted, 0) : (1, 0) }; pair.Item1 = 1; return pair; }).ToImmutableArray(); private readonly Items _converted = []; public sealed class Items : List<Id> { public static implicit operator int(Items values) => values.Count; }", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, int, object)> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, object>> { Rest = choose ? (_converted, (object)_items) : (1, (object)2) }; pair.Item8 = 3; return pair; }).ToImmutableArray(); private readonly Items _converted = []; public sealed class Items : List<Id> { public static implicit operator int(Items values) => values.Count; }", true)]
    [InlineData("public ImmutableArray<object> Get(bool choose) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<int, int>> { Rest = choose ? (_converted, 0) : (1, 0) }; pair.Item1 = 1; return (object)pair.Item8; }).OfType<object>().ToImmutableArray(); private readonly Items _converted = []; public sealed class Items : List<Id> { public static implicit operator int(Items values) => values.Count; }", false)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object, int)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object, int>> { Rest = new(_items, 0) }; pair.Item9 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, int, int, int, int, int, int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<object?>> { Rest = new() }; pair.Item1 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<List<Id>, int>> { Rest = MakeRest() }; pair.Item8 = null!; return (object)pair; }).ToImmutableArray(); private (List<Id>, int) MakeRest() => (_items, 0);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<List<Id>, int>> { Rest = MakeRest() }; pair.Item9 = 1; return (object)pair; }).ToImmutableArray(); private (List<Id>, int) MakeRest() => (_items, 0);", true)]
    [InlineData("public ImmutableArray<object> Get((List<Id>, int) rest) => new[] { 0 }.Select(_ => { var pair = new ValueTuple<int, int, int, int, int, int, int, ValueTuple<List<Id>, int>> { Rest = rest }; pair.Item8 = null!; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(); pair.Item2.Item1 = null!; return (object)pair; }).ToImmutableArray(); private (int, (List<Id>, int)) MakePair() => (0, (_items, 1));", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item1 = null; return (object)pair; }).ToImmutableArray(); private (List<Id>?, object) MakePair(object value) => (null, value);", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item1 = null; pair.Item2 = 1; return (object)pair; }).ToImmutableArray(); private (List<Id>?, object) MakePair(object value) => (null, value);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item1 = null; return (object)pair; }).ToImmutableArray(); private (List<Id>?, int) MakePair(object value) => (null, value.GetHashCode());", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item1 = null; pair.Item2.Item1 = 1; return (object)pair; }).ToImmutableArray(); private (List<Id>?, (int, object)) MakePair(object value) => (null, (0, value));", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(1); pair.Item1 = null; return (object)pair; }).ToImmutableArray(); private (List<Id>?, object) MakePair(object value) => (null, value);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item2 = 1; return (object)pair; }).ToImmutableArray(); private (int, object) MakePair(object value) => (0, value);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item1 = 1; return (object)pair; }).ToImmutableArray(); private (int, object) MakePair(object value) => (0, value);", true)]
    [InlineData("public ImmutableArray<(int, (object, object))> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item2.Item1 = 1; return pair; }).ToImmutableArray(); private (int, (object, object)) MakePair(object value) => (0, (value, value));", true)]
    [InlineData("public ImmutableArray<(int, (object, object))> Get() => new[] { 0 }.Select(_ => { var pair = MakePair(_items); pair.Item2.Item1 = 1; pair.Item2.Item2 = 2; return pair; }).ToImmutableArray(); private (int, (object, object)) MakePair(object value) => (0, (value, value));", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item1, pair.Item2) = (1, (object)_items); return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); (pair.Item1, pair.Item2) = (1, (object)2); return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool replace) => new[] { 0 }.Select(ignored => { var pair = (0, (object)_items); if (replace) (_, pair.Item2) = (1, (object)2); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (Left: (object)_items, Right: (object)2)); (pair.Item1, (pair.Item2.Left, pair.Item2.Right)) = (1, (pair.Item2.Right, pair.Item2.Left)); return pair.Item2.Right; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (Left: (object)_items, Right: (object)2)); (pair.Item1, (pair.Item2.Left, pair.Item2.Right)) = (1, (pair.Item2.Right, pair.Item2.Left)); return pair.Item2.Left; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); var source = (1, (object)_items); (_, pair.Item2) = source; return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item2, pair.Item2) = ((object)_items, 1); return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item2, pair.Item2) = (1, (object)_items); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item1, pair.Item2) = new[] { (1, (object)_items) }.First(); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (List<Id>?)null); (pair.Item1, pair.Item2) = new[] { (1, _items) }.First(); return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = new[] { (_items, (object)1) }.First(); return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = new[] { (1, (object)1), (2, (object)_items) }.Last(); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = new[] { (_items, (object)_items), (_items, (object)1) }.ElementAt(^1); return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<(List<Id>, object), bool> predicate) => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = new[] { (_items, (object)1) }.First(predicate); return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = Array.Empty<(List<Id>, object)>().FirstOrDefault((_items, 1)); return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = Array.Empty<(int, object)>().SingleOrDefault((1, _items)); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)_items); (_, pair.Item2) = Array.Empty<(int, object?)>().FirstOrDefault(); return pair.Item2!; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = new object[] { 1, _items }.Select(value => (_items, value)).First(); return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<(int, object), bool> predicate) => new[] { 0 }.Select(ignored => { var pair = (0, (object)1); (_, pair.Item2) = new[] { (1, (object)1) }.FirstOrDefault(predicate, (2, _items)); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = (0, (List<Id>?)null); (pair.Item1, pair.Item2) = source.First(); return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item1, pair.Item2) = source.Select(value => (value, (object)_items)).First(); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.First(); pair.Item2 = null; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => value).First(); pair.Item2 = null; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => value).First(); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(object, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => value).First(); pair.Item2 = null; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = source.SelectMany(value => new[] { (value, (object)_items) }).Select(value => value).First(); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => { value.Item2 = _items; return value; }).First(); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(object, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.First(); pair.Item2 = null; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, List<Id>?)> source) => new[] { 0 }.Select(_ => { var pair = source.First(); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, (int, List<Id>?))> source) => new[] { 0 }.Select(_ => { var pair = source.Last(); pair.Item2.Item2 = null; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, object)> source) => new[] { 0 }.Select(_ => { var pair = source.FirstOrDefault((0, (object)_items)); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<(int, object)> source) => new[] { 0 }.Select(_ => { var pair = source.FirstOrDefault((0, (object)_items)); pair.Item2 = 1; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => (_items, (object)value)).First(); pair.Item1 = null!; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => (_items, (object)_items)).First(); pair.Item1 = null!; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<(List<Id>, object), bool> predicate) => new[] { 0 }.Select(_ => { var pair = new[] { (_items, (object)1), (_items, (object)2) }.Where(predicate).First(); pair.Item1 = null!; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source, Func<(List<Id>, object), bool> predicate) => new[] { 0 }.Select(_ => { var pair = source.Select(value => (_items, (object)value)).Where(predicate).First(); pair.Item1 = null!; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = source.Select(value => (_items, (object)_items)).AsEnumerable().First(); pair.Item1 = null!; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = source.SelectMany(value => new[] { (value, (object)_items) }).First(); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => new[] { 0 }.Select(_ => { var pair = source.SelectMany(value => new[] { (_items, (object)_items) }).First(); pair.Item1 = null!; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source, Func<int, (List<Id>, object)> picker) => new[] { 0 }.Select(_ => { var pair = source.Select(picker).First(); pair.Item1 = null!; pair.Item2 = 1; return (object)pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = ((List<Id>?)null, 0); (pair.Item1, pair.Item2) = Current; return (object)pair; }).ToImmutableArray(); private (List<Id>, int) Current => (_items, 4);", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item1, pair.Item2) = System.Threading.Tasks.Task.FromResult((0, (object)_items)).GetAwaiter().GetResult(); return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(_ => { var pair = (0, (object)1); (pair.Item1, pair.Item2) = new Source(); return pair; }).ToImmutableArray(); private sealed class Source { public void Deconstruct(out int first, out object second) { first = 1; second = 2; } }", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { 0 }.Select(value => { var pair = (0, (object)1); (_, pair.Item2) = new Payload(_items); return pair; }).ToImmutableArray(); private sealed record Payload(List<Id> Values) { public void Deconstruct(out int first, out List<Id> second) { first = 1; second = Values; } }", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, (object)1); ((_, pair.Item2), _) = (new Payload(_items), 0); return pair.Item2; }).ToImmutableArray(); private sealed record Payload(List<Id> Values) { public void Deconstruct(out int first, out List<Id> second) { first = 1; second = Values; } }", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, (object)1); (_, pair.Item2) = new Payload(_items); pair.Item2 = 1; return pair.Item2; }).ToImmutableArray(); private sealed record Payload(List<Id> Values) { public void Deconstruct(out int first, out List<Id> second) { first = 1; second = Values; } }", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(value => { var pair = (0, 0); (_, pair.Item2) = new Payload(); return (object)pair; }).ToImmutableArray(); private sealed class Payload { public void Deconstruct(out int first, out Items second) { first = 0; second = new Items(); } } private sealed class Items : List<Id> { public static implicit operator int(Items items) => items.Count; }", false)]
    [InlineData("public int GetCount() => (int)_converted; private readonly Items _converted = []; private sealed class Items : List<Id> { public static explicit operator int(Items items) => items.Count; }", false)]
    [InlineData("public int? GetCount() => (int?)_converted; private readonly Items _converted = []; private sealed class Items : List<Id> { public static explicit operator int?(Items items) => items.Count; }", false)]
    [InlineData("public string GetCount() => (string)_converted; private readonly Items _converted = []; private sealed class Items : List<Id> { public static explicit operator string(Items items) => items.Count.ToString(); }", false)]
    [InlineData("public IReadOnlyCollection<Id> GetItems() => (ReadOnlyCollection<Id>)_converted; private readonly Items _converted = []; private sealed class Items : List<Id> { public static explicit operator ReadOnlyCollection<Id>(Items items) => items.AsReadOnly(); }", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = _rest; pair.Item1 = null!; return (object)pair; }).ToImmutableArray(); private (List<Id>, int) _rest = ([], 0);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = _wrapped.Item2; pair.Item2 = 1; return (object)pair; }).ToImmutableArray(); private (int, (List<Id>, int)) _wrapped = (0, ([], 0));", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = new[] { (_items, 0) }.First(); pair.Item2 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = System.Threading.Tasks.Task.FromResult((_items, 0)).GetAwaiter().GetResult(); pair.Item2 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var pair = Rest; pair.Item2 = 1; return (object)pair; }).ToImmutableArray(); private (List<Id>, int) Rest => (_items, 0);", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (_items, new Carrier(1)) }.Select(pair => { pair.Item2.Reset(); var outer = (0, pair); outer.Item1 = 1; return (object)outer; }).ToImmutableArray(); public record struct Carrier(object Value) { public void Reset() => Value = 2; }", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var original = (_items, 0); Action replace = () => original.Item2 = 1; replace(); var pair = (0, original); pair.Item1 = 1; return (object)pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)_items) }.Select(pair => { pair.Item2 = 1; return pair; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair.Item2; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)_items) }.Select(pair => { pair.Item2 = 1; return pair.Item2; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair; }).Select(pair => pair.Item2).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)_items) }.Select(pair => { pair.Item2 = 1; return pair; }).Select(pair => pair.Item2).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get(IEnumerable<(int, object)> input) => input.Select(pair => { pair.Item2 = _items; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { (0, new Carrier(1)) }.Select(pair => { pair.Item2.Reset(); return pair; }).Select(pair => pair.Item1).ToImmutableArray(); public record struct Carrier(object Value) { public void Reset() => Value = 2; }", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair; }).OfType<(int, object)>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)_items) }.Select(pair => { pair.Item2 = 1; return pair; }).OfType<(int, object)>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair.Item2; }).OfType<List<Id>>().Cast<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = _items; return pair.Item2; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)_items) }.Select(pair => { pair.Item2 = 1; return pair.Item2; }).OfType<List<Id>>().Cast<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = ((object)_items, 0); return pair.Item2; }).OfType<List<Id>>().Cast<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(object, int)> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = ((object)_items, 0); return pair.Item2; }).OfType<(object, int)>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = ((object)_items, 0); return pair.Item2; }).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(object, int)> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = ((object)1, 0); return pair.Item2; }).OfType<(object, int)>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(int, object)> Get() => new[] { (0, (object)1) }.Select(pair => { pair.Item2 = ((object)_items, 0); return pair; }).OfType<(int, object)>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var original = (0, ((object)_items, 0)); (long, object) copy = original; copy.Item1 = 1; return copy.Item2; }).OfType<List<Id>>().Cast<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<(object, int)> Get() => new[] { 0 }.Select(_ => { var original = (0, ((object)_items, 0)); (long, object) copy = original; copy.Item1 = 1; return copy.Item2; }).OfType<(object, int)>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get(int count) => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); while (count-- > 0) pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object)> Get(bool fail) => new[] { 0 }.Select(_ => { var pair = (0, (object)_items); if (fail) throw new InvalidOperationException(); pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, object?)> Get() => new[] { 0 }.Select(_ => { var pair = Initial(); pair.Item2 ??= _items; return pair; }).ToImmutableArray(); private static (int, object?) Initial() => (0, null);", true)]
    [InlineData("public ImmutableArray<(string?, object)> Get() => new[] { 0 }.Select(_ => { var original = (new Metric(0), (object)1); (string?, object) pair = original; pair.Item1 ??= \"default\"; return pair; }).ToImmutableArray(); public readonly record struct Metric(int Value) { public static implicit operator string?(Metric metric) => null; }", false)]
    [InlineData("public ImmutableArray<(int, (int, object)?)> Get() => new[] { 0 }.Select(_ => { var original = (0, (object)_items); var pair = (0, ((int, object)?)original); pair.Item1 = 1; return pair; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<(int, Carrier)> Get() => new[] { 0 }.Select(_ => { var pair = (0, new Carrier((object)_items)); pair.Item2.Reset(); return pair; }).ToImmutableArray(); public record struct Carrier(object Value) { public void Reset() => Value = 1; }", false)]
    [InlineData("public ImmutableArray<(Box, object)> Get() => new[] { 0 }.Select(_ => { var original = (new Source(_items), (object)1); (Box, object) copy = original; copy.Item2 = 2; return copy; }).ToImmutableArray(); public readonly record struct Source(object Value) { public static implicit operator Box(Source source) => new(source.Value); } public readonly record struct Box(object Value);", true)]
    [InlineData("public ImmutableArray<(Box, object)> Get() => new[] { 0 }.Select(_ => { var original = (new Source(_items), (object)1); (Middle, object) middle = original; (Box, object) copy = middle; copy.Item2 = 2; return copy; }).ToImmutableArray(); public readonly record struct Source(object Value) { public static implicit operator Middle(Source source) => new(source.Value); } public readonly record struct Middle(object Value) { public static implicit operator Box(Middle source) => new(source.Value); } public readonly record struct Box(object Value);", true)]
    [InlineData("public ImmutableArray<(Box, object)> Get() => new[] { 0 }.Select(_ => { var original = (new Source(0), (object)1); (Middle, object) middle = original; (Box, object) copy = middle; copy.Item2 = 2; return copy; }).ToImmutableArray(); public readonly record struct Source(object Value) { public static implicit operator Middle(Source source) => new(source.Value); } public readonly record struct Middle(object Value) { public static implicit operator Box(Middle source) => new(source.Value); } public readonly record struct Box(object Value);", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => { var values = new object[] { _items }; values[0] = 1; return values; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var index = 0; var values = new object[] { 1 }; values[index] = 2; return (object)index; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var count = 0; count++; return (object)count; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<Carrier> Get() => new[] { 0 }.Select(_ => { var value = new Carrier(_items); value.Reset(); return value; }).ToImmutableArray(); public record struct Carrier(object Value) { public void Reset() => Value = 1; }", false)]
    [InlineData("public ImmutableArray<Carrier> Get() => new[] { 0 }.Select(_ => { var value = new Carrier(_items); value.Inspect(); return value; }).ToImmutableArray(); public record struct Carrier(object Value) { public readonly object Inspect() => Value; }", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.Select(_ => { var view = (IReadOnlyList<Id>)_items; view.GetEnumerator().Dispose(); return (object)view; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { var alias = values; values[0] = _items; return alias.DistinctBy(_ => 0).Select(value => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[,] { { _items, 1 } } }.Select(values => { values[0, 1] = 1; return values.Cast<object>().Select(value => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[,] { { _items, 1 } } }.Select(values => { values[0, 0] = 1; return values.Cast<object>().Select(value => value).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[,] { { 1, 2 }, { 3, 4 } } }.Select(values => { values[1, 0] = _items; return values.Cast<object>().ElementAt(2); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[,] { { 1, 2 }, { 3, 4 } } }.Select(values => { values[1, 0] = _items; return values.Cast<object>().ElementAt(1); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[,,] { { { 1, 2 } }, { { 3, 4 } } } }.Select(values => { values[1, 0, 1] = _items; return values.Cast<object>().Reverse().DistinctBy(_ => 0).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(int column) => new[] { new object[,] { { _items, 1 } } }.Select(values => { values[0, column] = 1; return values.Cast<object>().Select(value => value).ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object[,] original) => new[] { original }.Where(values => { values[0, 0] = _items; return true; }).Select(values => values[0, 0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(int rows) => new[] { new object[rows, 1] }.Where(values => { values[0, 0] = _items; return true; }).Select(values => values[0, 0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { (object[,])(object)new object[] { 1 } }.Where(values => { values[0, 0] = _items; return true; }).Select(values => values[0, 0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[,] { { 1 } } }.Select(values => { values[-1, 0] = _items; return values.Cast<object>().Select(value => value).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[,] { { 1 } } }.Select(values => { values[0, 1] = _items; return values.Cast<object>().Select(value => value).ToImmutableArray(); }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get(bool update) => new[] { new List<object> { 1 } }.Select(values => { var alias = values; if (update) alias[0] = _items; return alias.ToImmutableArray(); }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Select(values => { try { return values.ToImmutableArray(); } finally { values[0] = _items; } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<ImmutableArray<object>> Get() => new[] { new object[] { 1 } }.Where(values => { values[0] = _items; return true; }).Select(values => values.ToImmutableArray()).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { try { throw new InvalidOperationException(); } catch (InvalidOperationException) { return true; } finally { values[0] = _items; } }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { try { return values[0]; } finally { values[0] = _items; } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { if (values.Length != 0) return values; try { throw new InvalidOperationException(); } finally { values[0] = _items; } }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new[] { KeyValuePair.Create(0, (object)1) } }.Select(pairs => { try { return ImmutableDictionary<int, object>.Empty.AddRange(pairs)[0]; } finally { pairs[0] = KeyValuePair.Create(0, (object)_items); } }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 0, 0 } }.Where(values => { values[0] = 1; return true; }).Where(values => { values[1] = _items; return true; }).Select(values => values[1]).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { values = new object[1]; values[0] = _items; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Where(values => { void Set() => values[0] = _items; return true; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object?> Get(bool update) => new[] { new object?[] { null } }.Select(values => { values[0] ??= update ? (object)_items : 1; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select((values, index) => { values[0] = new object(); values[0] ??= _items; return index >= 0 ? values[0] : (object)1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { new object() } }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { Array.Empty<object>() } }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { new object[0] } }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { new int?() } }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new List<object> { 1 } }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[1] }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<object?> source) => new[] { new List<object?>(source) }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { values[0] = null; return values; }).Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.SelectMany(values => new[] { 0 }.Select(_ => { values[0] ??= _items; return values[0]; })).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.SelectMany(values => new int[1].Select(_ => { values[0] ??= _items; return values[0]; })).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object?[] input) => new[] { input }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object?[] values) => new[] { 0 }.Select(_ => { values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(object?[] input) => new[] { new object?[] { 1 } }.Select(values => { values = input; values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new Values() }.Select(values => { values[0] ??= _items; return values[0]; }).ToImmutableArray(); private sealed class Values : List<object?> { public Values() => Add(null); }", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { values[0] = null; values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { SetNull(values); values[0] ??= _items; return values[0]; }).ToImmutableArray(); private static void SetNull(object?[] values) => values[0] = null;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { SetNull(ref values[0]); values[0] ??= _items; return values[0]; }).ToImmutableArray(); private static void SetNull(ref object? value) => value = null;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { ref var alias = ref values[0]; alias = null; values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { void Clear() => values[0] = null; Clear(); values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object?[] { 1 } }.Select(values => { Action clear = () => values[0] = null; clear(); values[0] ??= _items; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool update) => new[] { new object[] { _items } }.Select(values => { if (update) values[0] = 1; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool readFirst) => new[] { new object[] { 1 } }.Select(values => { if (readFirst) return values[0]; values[0] = _items; return 1; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { void Set() => values[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(object[] other) => new[] { new object[] { 1 } }.Select(values => { other[0] = _items; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { 1 } }.Select(values => { var other = new object[1]; other[0] = _items; var value = 0; value = 1; return values[0]; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.Select(values => { values[0] ??= 1; return values[0]; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { new object[] { 1 } }.Select(values => { values[0] = _items; return values[0]; }).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new RecordBox(_items) }.Select(box => box with { Value = 1 }).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(bool flag) => new[] { new RecordBox(_items) }.Select(box => flag ? box : new RecordBox(1)).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool flag) => new[] { new RecordBox(_items) }.Select(box => flag ? box : new RecordBox(1)).Select(box => box).Select(box => box.Value).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { 1 }.Select(value => value as string).Select(_ => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<RecordBox> input) => input.Select(box => box).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<RecordBox, RecordBox> map) => new[] { new RecordBox(_items) }.Select(map).Select(box => box.Value).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => Array.Empty<RecordBox>().Select(box => box).Select(_ => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.Select(include => { return include ? (object)_items : 0; }).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.Select(include => { Set(ref include); return include ? (object)_items : 0; }).ToImmutableArray(); private static void Set(ref bool value) => value = true;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.Select(include => { Set(out include); return include ? (object)_items : 0; }).ToImmutableArray(); private static void Set(out bool value) => value = true;", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => { include = true; return include ? new[] { 0 } : Array.Empty<int>(); }, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new[] { false }, (source, item) => { item = true; return item ? (object)_items : 0; }).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.Select(include => new[] { 0 }.Select(_ => { include = true; return include ? (object)_items : 0; }).ToImmutableArray()).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<List<Id>> source) => source.Select(value => (object)value).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> source) => source.Select(value => (object)value).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false, true }.SelectMany(include => include ? new[] { 0 } : Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(bool include) => new[] { include }.SelectMany(value => value ? new[] { 0 } : Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => include ? new object[] { _items } : Array.Empty<object>()).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { false }.SelectMany(include => new[] { true }, (source, item) => source ? (object)_items : 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { true }.SelectMany(include => new[] { false }, (source, item) => item ? (object)_items : 0).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { true }.SelectMany(include => new[] { true }, (source, item) => item ? (object)_items : 0).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new object[] { _items }.SelectMany(_ => new[] { 0 }, (source, item) => source).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { new object[] { _items } }.SelectMany(values => values.Where(_ => true), (source, item) => item).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany((source, index) => new object[] { index, _items }, (source, item) => item).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => Array.Empty<int>(), (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => ImmutableHashSet<int>.Empty, (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => ImmutableHashSet<int>.Empty.SelectMany(_ => new[] { 0 }, (source, item) => (object)_items).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }, (source, item) => item).OfType<int>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }, (source, item) => item).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> input) => input.SelectMany(_ => new[] { 0 }, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, IEnumerable<int>> selector) => new[] { 0 }.SelectMany(selector, (source, item) => (object)_items).ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, IEnumerable<int>> selector) => new[] { 0 }.SelectMany(selector, (source, item) => (object)item).ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => new[] { 0 }, selector).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => Array.Empty<int>(), selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => ImmutableHashSet<int>.Empty, selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(IEnumerable<int> items, Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => items, selector).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(_ => new int[] { }, selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, int, int> selector) => new[] { 0 }.SelectMany(_ => new[] { 0 }, selector).OfType<object>().ToImmutableArray();", false)]
    [InlineData("public ImmutableArray<object> Get(Func<int, IEnumerable<int>> collection, Func<int, int, List<Id>> selector) => new[] { 0 }.SelectMany(collection, selector).OfType<object>().ToImmutableArray();", true)]
    [InlineData("public ImmutableArray<int> Get() => new[] { 0 }.SelectMany(_ => new object[] { _items }).OfType<int>().ToImmutableArray();", false)]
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
    public async Task Analyze_Should_CheckCollectionProtection_When_ReturnValueVaries(string member, bool reports)
    {
        var source = $$"""
            public sealed class Model : IEntity{{(member.Contains("IView.", StringComparison.Ordinal) ? ", IView" : "")}}
            {
                private readonly List<Id> _items = [];
                {{member}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.True(reports == diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"), member);
    }

    [Theory(DisplayName = "Only reaching updates are expanded in a chain of tuple assignments")]
    [InlineData("1", false, false)]
    [InlineData("_items", false, true)]
    [InlineData("1", true, false)]
    [InlineData("_items", true, true)]
    public async Task Analyze_Should_OnlyExpandReachingUpdates_When_TupleAssignmentsReadEarlierValues(string initialValue, bool conditional, bool reports)
    {
        const string assignment = "pair = keep ? pair : (0, (object)1);";
        var updates = string.Join(Environment.NewLine, Enumerable.Repeat(conditional ? $"if (apply) {assignment}" : assignment, 24));
        var source = $$"""
            public sealed class Model : IEntity
            {
                private readonly List<Id> _items = [];

                public ImmutableArray<(int, object)> Get(bool keep, bool apply) => new[] { 0 }.Select(_ =>
                {
                    var pair = (0, (object){{initialValue}});
                    {{updates}}
                    return pair;
                }).ToImmutableArray();
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Theory(DisplayName = "Exposed out and ref parameter assignments are checked for collection protection")]
    [InlineData("public void Get(out IReadOnlyCollection<Id> items) => items = _items;", true)]
    [InlineData("public void Get(out IReadOnlyCollection<Id> items) => items = _items.AsReadOnly();", false)]
    [InlineData("internal void Get(ref object items) => items = _items;", true)]
    [InlineData("public void Get(ref IReadOnlyCollection<Id>? items) => items ??= _items;", true)]
    [InlineData("public void Get(out IReadOnlyCollection<Id> items) { var pair = (_items, 0); (items, _) = pair; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)_items, 0); values.Item2 = 1; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var original = ((object)_items, 0); var copy = original; copy.Item2 = 1; (items, _) = copy; }", true)]
    [InlineData("public void Get(out object items) { var original = ((object)1, 0); var copy = original; original.Item1 = _items; copy.Item2 = 1; (items, _) = copy; }", false)]
    [InlineData("public void Get(out object items) { var original = ((object)_items, 0); var copy = original; original.Item1 = 1; copy.Item2 = 1; (items, _) = copy; }", true)]
    [InlineData("public void Get(out object items) { var original = ((object)1, 0); original.Item1 = _items; var copy = original; copy.Item2 = 1; (items, _) = copy; }", true)]
    [InlineData("public void Get(out object items) { var original = ((0, (object)_items), 0); var copy = original; var next = copy; next.Item2 = 1; ((_, items), _) = next; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); values.Item2 = 1; (items, _) = values; }", false)]
    [InlineData("public void Get(out object items) { var values = ((object)_items, 0); values.Item1 = 1; (items, _) = values; }", false)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); values.Item1 = _items; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)_items, 0); values.Item1 = values.Item1; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); values.Item1 = values.Item1; (items, _) = values; }", false)]
    [InlineData("public void Get(bool change, out object items) { var values = ((object)_items, 0); if (change) values.Item1 = 1; (items, _) = values; }", true)]
    [InlineData("public void Get(out object items) { var values = ((0, (object)_items), 0); values.Item2 = 1; ((_, items), _) = values; }", true)]
    [InlineData("public void Get(out int count) { var values = (0, (object)_items); values.Item2 = 1; (count, _) = values; }", false)]
    [InlineData("public void Get(out object items) { var values = (_items, 0); ref var alias = ref values; (items, _) = alias; }", true)]
    [InlineData("public void Get(out object items) { var values = ((object)1, 0); try { values.Item1 = _items; (items, _) = values; } finally { } }", true)]
    [InlineData("void IOutputView.GetExplicit(out IReadOnlyCollection<Id> items) => items = _items;", true)]
    [InlineData("public void Get(ref IReadOnlyCollection<Id> left, ref IReadOnlyCollection<Id> right) => left = ref right;", false)]
    [InlineData("public void Get(IReadOnlyCollection<Id> items) => items = _items;", false)]
    [InlineData("private void Get(out IReadOnlyCollection<Id> items) => items = _items;", false)]
    [InlineData("public void Get() { void Local(out IReadOnlyCollection<Id> items) => items = _items; Local(out _); }", false)]
    public async Task Analyze_Should_CheckAssignedCollection_When_ParameterExposesOutput(string member, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public interface IOutputView
            {
                void GetExplicit(out IReadOnlyCollection<Id> items) => items = Array.Empty<Id>();
            }

            public sealed class Model : IEntity, IOutputView
            {
                private readonly List<Id> _items = [];
                {{member}}
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports ? ["PDOMAIN005"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Fact(DisplayName = "Captured primary constructor parameters are checked when the compiler stores their values")]
    public async Task Analyze_Should_CheckCapturedState_When_EntityUsesPrimaryConstructor()
    {
        var compilation = CreateCompilation("""
            public sealed class Model(int value) : IEntity
            {
                public int Value => value;
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal("PDOMAIN002", Assert.Single(diagnostics).Id);
    }

    [Theory(DisplayName = "Collection exposure is validated when stored values are assigned in a constructor")]
    [InlineData("public readonly IReadOnlyCollection<Id> Items;", "Array.AsReadOnly(Array.Empty<Id>())", false)]
    [InlineData("public readonly IReadOnlyCollection<Id> Items;", "new List<Id>()", true)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; }", "Array.AsReadOnly(Array.Empty<Id>())", false)]
    [InlineData("public IReadOnlyCollection<Id> Items { get; private set; }", "new List<Id>()", true)]
    [InlineData("public IReadOnlyCollection<Id>? Items { get; private set; }", "null", false)]
    public async Task Analyze_Should_CheckAssignedCollection_When_StorageIsInitializedInConstructor(
        string declaration, string value, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                {{declaration}}
                public Model() => Items = {{value}};
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports ? ["PDOMAIN005"] : [], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    [Theory(DisplayName = "Deconstruction checks the value reaching each exposed collection")]
    [InlineData("(Items, _) = (_items, 0);", true)]
    [InlineData("(Items, _) = (_items.AsReadOnly(), 0);", false)]
    [InlineData("(_, Items) = (_items, _items.AsReadOnly());", false)]
    [InlineData("(_, (Items, _)) = (0, (_items, 0));", true)]
    [InlineData("var values = (_items, 0); (Items, _) = values;", true)]
    [InlineData("var values = (_items.AsReadOnly(), 0); (Items, _) = values;", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); (Items, _) = values;", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items, 0); (Items, _) = values;", true)]
    [InlineData("var original = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); var copy = original; (Items, _) = copy;", false)]
    [InlineData("var values = (0, ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 1)); (_, (Items, _)) = values;", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); values.Item2 = 1; (Items, _) = values;", false)]
    [InlineData("var values = (new Source(_items, 0), 0); values.Item2 = 1; ((Items, _), _) = values;", true)]
    [InlineData("Run(); void Run() { var values = ((IReadOnlyCollection<Id>)_items, 0); values.Item2 = 1; (Items, _) = values; }", true)]
    [InlineData("_ = new[] { 0 }.Select(value => { var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); values.Item2 = 1; (Items, _) = values; return 0; }).ToArray();", false)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); values.Item1 = _items; (Items, _) = values;", true)]
    [InlineData("var values = ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0); ref var alias = ref values; alias.Item1 = _items; (Items, _) = values;", true)]
    [InlineData("(IReadOnlyCollection<Id>, int) values; values = (_items, 0); (Items, _) = values;", true)]
    [InlineData("(Items, _) = _items.Count == 0 ? ((IReadOnlyCollection<Id>)_items, 0) : (_items.AsReadOnly(), 0);", true)]
    [InlineData("(Items, _) = _items.Count switch { 0 => ((IReadOnlyCollection<Id>)_items.AsReadOnly(), 0), _ => (_items, 0) };", true)]
    [InlineData("(Items, _) = new Source(_items, 0);", true)]
    [InlineData("(Items, _) = (null!, 0);", false)]
    public async Task Analyze_Should_CheckAssignedCollection_When_StorageIsUpdatedByDeconstruction(string assignment, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed record Source(List<Id> Items, int Count);
            public sealed class Model : IEntity
            {
                private readonly List<Id> _items = [];
                public IReadOnlyCollection<Id> Items { get; private set; } = Array.AsReadOnly(Array.Empty<Id>());
                public void Change()
                {
                    {{assignment}}
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Theory(DisplayName = "Deconstruction recognizes standard conversions to read-only memory")]
    [InlineData("new Memory<Id>(new Id[1])", false)]
    [InlineData("new Id[1]", false)]
    [InlineData("new CustomView()", true)]
    public async Task Analyze_Should_RespectCollectionConversions_When_StorageIsUpdatedByDeconstruction(
        string value, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                public ReadOnlyMemory<Id> Items { get; private set; }
                public void Change()
                {
                    (Items, _) = ({{value}}, 0);
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Theory(DisplayName = "Tuple and Deconstruct outputs use the conversion to the target member type")]
    [InlineData("ReadOnlyMemory<Id>", "var values = (new Memory<Id>(new Id[1]), 0); (Items, _) = values;", false)]
    [InlineData("ReadOnlyMemory<Id>", "var values = (new Id[1], 0); (Items, _) = values;", false)]
    [InlineData("ReadOnlyMemory<Id>", "(Items, _) = new MemoryResult(new Memory<Id>(new Id[1]), 0);", false)]
    [InlineData("ReadOnlyMemory<Id>", "var values = (new CustomView(), 0); (Items, _) = values;", true)]
    [InlineData("CustomResult", "var values = (new List<Id>(), 0); (Items, _) = values;", true)]
    [InlineData("CustomResult", "var values = (default(Id), 0); (Items, _) = values;", false)]
    [InlineData("CustomResult", "(Items, _) = new ProjectedResult<List<Id>>(new List<Id>(), 0);", true)]
    [InlineData("CustomResult", "(Items, _) = new ProjectedResult<Id>(default, 0);", false)]
    [InlineData("ReadOnlyMemory<Id>", "(Items, _) = new ProjectedResult<CustomView>(new CustomView(), 0);", true)]
    public async Task Analyze_Should_RespectElementConversion_When_AnAlreadyTypedValueIsDeconstructed(
        string targetType, string assignment, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public sealed record MemoryResult(Memory<Id> Items, int Count);
            public sealed record ProjectedResult<T>(T Items, int Count);
            public sealed class Model : IEntity
            {
                public {{targetType}} Items { get; private set; }
                public void Change()
                {
                    {{assignment}}
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports, diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Fact(DisplayName = "Unsupported members are skipped when a model uses events, constants and write-only properties")]
    public async Task Analyze_Should_CheckWritableState_When_OtherMembersArePresent()
    {
        var compilation = CreateCompilation("""
            public sealed class Model : IEntity
            {
                public const int Capacity = 10;
                public event Action? Changed;
                public Id WriteOnly { set => Changed?.Invoke(); }
                public void Change() => WriteOnly = default;
                private sealed class Nested;
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal("PDOMAIN003", Assert.Single(diagnostics).Id);
    }

    [Fact(DisplayName = "Incomplete expressions do not crash the analyzer while an entity is being edited")]
    public async Task Analyze_Should_IgnoreUnresolvedDeconstruction_When_CodeDoesNotCompile()
    {
        var compilation = CreateCompilation("""
            public sealed class Model : IEntity
            {
                public IReadOnlyCollection<Id>? Items { get; private set; }
                public void Update() { (Items, _) = new object(); }
                public object Get() => Unknown;
                public object BrokenInitializer() => new Holder<object> { Unknown = { 0 } };
                public object BrokenCollectionInitializer() => new ReadOnlyCollection<object>(new List<object> { { 0, 1 } });
                public object Handler() => M;
                private static void M() { }
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Contains(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        Assert.Empty(diagnostics);
    }

    [Theory(DisplayName = "Incomplete expressions do not crash collection analysis")]
    [InlineData("((object[])[new List<Id>()])[]")]
    [InlineData("(new ValueTuple<object, int>(new List<Id>(), 1) { Unknown = 1 }).Item1")]
    [InlineData("unknown with { }")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, _ => { return; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); (_, pair.Item2) = new object(); return pair; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); ((_, pair.Item2), _) = (new object(), 0); return pair; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); dynamic payload = new object(); (_, pair.Item2) = payload; return pair; }).ToImmutableArray()")]
    [InlineData("Enumerable.Select<int, object>(new[] { 0 }, value => { var pair = (0, (object)1); (_, pair.Item2, _) = new ValueTuple<int, int>(0, 1); return pair; }).ToImmutableArray()")]
    public async Task Analyze_Should_HandleIncompleteExpressions_When_CodeDoesNotCompile(string expression)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model : IEntity
            {
                public object Get() => {{expression}};
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Contains(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
    }

    [Fact(DisplayName = "An unresolved positional base constructor does not crash collection analysis")]
    public async Task Analyze_Should_HandleUnresolvedPositionalBaseConstructor_When_CodeDoesNotCompile()
    {
        var compilation = CreateCompilation("""
            public record BaseBox(object Value);
            public sealed record DerivedBox(object Value) : BaseBox(Value, 1);

            public sealed class Model : IEntity
            {
                public DerivedBox Get() => new(new List<Id>());
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Contains(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
    }

    [Fact(DisplayName = "One diagnostic uses each source location when two derived entities share an invalid base")]
    public async Task Analyze_Should_ReportOnce_When_SourceBaseIsShared()
    {
        var compilation = CreateCompilation("""
            public abstract class Base
            {
                public Id GetterOnly { get; }
                protected internal Id Writable;
                public ref Id Borrow() => ref Writable;
                internal IReadOnlyCollection<Id> Items => new List<Id>();
            }

            public sealed class First : Base, IEntity;
            public sealed class Second : Base, IEntity;
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(3, diagnostics.Count(diagnostic => diagnostic.Id == "PDOMAIN003"));
        Assert.Single(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN005");
        Assert.All(diagnostics, diagnostic => Assert.Equal("Model.cs", diagnostic.Location.SourceTree?.FilePath));
    }

    [Theory(DisplayName = "A source base collection is checked when an entity inherits its effective getter or method")]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public override IReadOnlyCollection<Id> Items => _items.AsReadOnly();", "", false)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public override IReadOnlyCollection<Id> Items => base.Items;", "", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public override IReadOnlyCollection<Id> Items => _items.AsReadOnly();", "public sealed class Second : Base, IEntity;", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items => _items;",
        "public new IReadOnlyCollection<Id> Items => _items.AsReadOnly();", "", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Items { get => _items; set { } }",
        "public override IReadOnlyCollection<Id> Items { set { } }", "", true)]
    [InlineData("public virtual IReadOnlyCollection<Id> Get() => _items;",
        "public override IReadOnlyCollection<Id> Get() => _items.AsReadOnly();", "", false)]
    [InlineData("public virtual void Get(out IReadOnlyCollection<Id> items) => items = _items;",
        "public override void Get(out IReadOnlyCollection<Id> items) => items = _items.AsReadOnly();", "", false)]
    public async Task Analyze_Should_CheckEffectiveBaseCollection_When_EntitiesOverrideMembers(
        string baseMember, string derivedMember, string otherEntity, bool reports)
    {
        var compilation = CreateCompilation($$"""
            public abstract class Base
            {
                protected readonly List<Id> _items = [];
                public Id WriteOnly { set { } }
                {{baseMember}}
            }

            public sealed class Model : Base, IEntity
            {
                {{derivedMember}}
            }

            {{otherEntity}}
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(reports ? 1 : 0, diagnostics.Count(diagnostic => diagnostic.Id == "PDOMAIN005"));
    }

    [Fact(DisplayName = "An override of a generic base getter replaces the inherited getter through an intermediate class")]
    public async Task Analyze_Should_SkipOverriddenBaseGetter_When_AncestorsAreGeneric()
    {
        var compilation = CreateCompilation("""
            public abstract class Base<T>
            {
                protected readonly List<T> _items = [];
                public virtual IReadOnlyCollection<T> Items => _items;
            }

            public abstract class Intermediate : Base<Id>
            {
                public override IReadOnlyCollection<Id> Items => _items;
            }

            public sealed class Model : Intermediate, IEntity
            {
                public override IReadOnlyCollection<Id> Items => _items.AsReadOnly();
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN005");
    }

    [Fact(DisplayName = "External getters are exempt when an entity inherits library state")]
    public async Task Analyze_Should_RespectExternalGetterOnlyState_When_BaseComesFromMetadata()
    {
        var external = CreateCompilation("""
            public abstract class External : IWritableReference
            {
                private Id _id;
                public Id GetterOnly { get; }
                public Id Setter { get; set; }
                ref Id IWritableReference.Borrow() => ref _id;
            }
            """, assemblyName: "ExternalDomain");
        using var stream = new MemoryStream();
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.True(external.Emit(stream, cancellationToken: cancellationToken).Success);
        var compilation = CreateCompilation("public sealed class Model() : External, IEntity;")
            .AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage().Contains("External.Setter", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage().Contains("Borrow", StringComparison.Ordinal));
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("PDOMAIN003", diagnostic.Id);
            Assert.Equal("Model.cs", diagnostic.Location.SourceTree?.FilePath);
        });
    }

    [Fact(DisplayName = "Unrelated classes are ignored when they use mutable collections and writable properties")]
    public async Task Analyze_Should_IgnoreUnrelatedClasses_When_SourceUsesSimilarShapes()
    {
        var compilation = CreateCompilation("""
            public sealed class Model
            {
                public List<Id> Values { get; set; } = [];
                public int Count;
            }

            public class UnrelatedBase
            {
                public IEnumerable<Id> Items => new List<Id>();
            }

            public struct UnrelatedStruct
            {
                public IEnumerable<Id> Items => new List<Id>();
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Theory(DisplayName = "State types include domain and collection constraints when a model declares generic storage")]
    [InlineData("AbstractValue")]
    [InlineData("IEnumerable<Id>")]
    public async Task Analyze_Should_AcceptGenericState_When_TheFieldHasADomainConstraint(string constraint)
    {
        var compilation = CreateCompilation($$"""
            public sealed class Model<T> : IEntity where T : {{constraint}}
            {
                private T? _value;
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "The analyzer ignores projects without a reference to the domain contract")]
    public async Task Analyze_Should_SkipCompilation_When_EntityContractIsMissing()
    {
        var compilation = CreateWithoutDomainLibrary("public sealed class Model;");

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "Entity diagnostics still run when only the entity contract resolves")]
    public async Task Analyze_Should_HandleMissingOptionalSymbols_When_EntityContractResolves()
    {
        var compilation = CreateWithoutDomainLibrary("""
            namespace PANiXiDA.Core.Domain.Entities
            {
                public interface IEntity;
                public sealed class Model : IEntity
                {
                    private int _value;
                }
            }
            """);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal("PDOMAIN002", Assert.Single(diagnostics).Id);
    }

    private static CSharpCompilation CreateWithoutDomainLibrary(string source)
    {
        return CSharpCompilation.Create("IsolatedModel", [CSharpSyntaxTree.ParseText(source, path: "IsolatedModel.cs")],
            References.Where(reference => reference.Display != typeof(IEntity).Assembly.Location),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static CSharpCompilation CreateCompilation(string source, string assemblyName = "DomainStateAnalyzerTests")
    {
        var tree = CSharpSyntaxTree.ParseText(StateTypes + Environment.NewLine + source, path: "Model.cs");
        return CSharpCompilation.Create(assemblyName, [tree], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(CSharpCompilation compilation)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.DoesNotContain(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
        Assert.All(diagnostics, diagnostic => Assert.Equal("PDomain", diagnostic.Descriptor.Category));
        return diagnostics;
    }
}
