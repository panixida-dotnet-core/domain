namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string EventImmutabilityRule = "PDOMAIN009";

    [Theory(DisplayName = "Collection types follow immutability and scalar payload rules independently")]
    [InlineData("int[]", false)]
    [InlineData("List<int>", false)]
    [InlineData("Dictionary<int, string>", false)]
    [InlineData("HashSet<int>", false)]
    [InlineData("Queue<int>", false)]
    [InlineData("Stack<int>", false)]
    [InlineData("IEnumerable<int>", false)]
    [InlineData("IReadOnlyCollection<int>", false)]
    [InlineData("IReadOnlyDictionary<int, string>", false)]
    [InlineData("IImmutableList<int>", false)]
    [InlineData("ReadOnlyCollection<int>", false)]
    [InlineData("ReadOnlyDictionary<int, string>", false)]
    [InlineData("ReadOnlySet<int>", false)]
    [InlineData("ImmutableArray<int>.Builder", false)]
    [InlineData("ImmutableList<int>.Builder", false)]
    [InlineData("ImmutableDictionary<int, string>.Builder", false)]
    [InlineData("ImmutableArray<MutableCollectionElement>", false)]
    [InlineData("ImmutableList<MutableCollectionElement>", false)]
    [InlineData("ImmutableDictionary<MutableCollectionElement, string>", false)]
    [InlineData("ImmutableDictionary<string, MutableCollectionElement>", false)]
    [InlineData("FrozenSet<MutableCollectionElement>", false)]
    [InlineData("FrozenDictionary<string, MutableCollectionElement>", false)]
    [InlineData("ImmutableArray<ImmutableList<MutableCollectionElement>>", false)]
    [InlineData("ImmutableArray<object>", false)]
    [InlineData("ImmutableArray<List<int>>", false)]
    [InlineData("Memory<int>", false)]
    [InlineData("ReadOnlyMemory<int>", false)]
    [InlineData("ImmutableArray<int>", true)]
    [InlineData("ImmutableList<int>", true)]
    [InlineData("ImmutableHashSet<int>", true)]
    [InlineData("ImmutableSortedSet<int>", true)]
    [InlineData("ImmutableDictionary<int, string>", true)]
    [InlineData("ImmutableSortedDictionary<int, string>", true)]
    [InlineData("ImmutableQueue<int>", true)]
    [InlineData("ImmutableStack<int>", true)]
    [InlineData("FrozenSet<int>", true)]
    [InlineData("FrozenDictionary<int, string>", true)]
    [InlineData("ImmutableArray<ImmutableCollectionElement>", true)]
    [InlineData("ImmutableArray<ImmutableArray<int>>", true)]
    [InlineData("ImmutableDictionary<string, ImmutableArray<ImmutableCollectionElement>>", true)]
    [InlineData("FrozenDictionary<MutableCollectionElement, string>", false)]
    public async Task EventCollections_Should_MatchReflectionCases_When_PayloadTypeIsClosed(string collectionType, bool immutable)
    {
        var source = $$"""
            public abstract record CollectionPayload<T>(T Items) : DomainEvent;
            public sealed record CollectionEvent : CollectionPayload<{{collectionType}}>
            {
                public CollectionEvent({{collectionType}} items) : base(items) { }
            }

            public sealed record ImmutableCollectionElement(int Value);
            public sealed class MutableCollectionElement
            {
                public int Value { get; set; }
            }
            """;
        var compilation = CreateCompilation(Imports + "\n" + source, DomainAssembly);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(immutable ? [EventPayloadRule] : [EventImmutabilityRule, EventPayloadRule],
            diagnostics.Select(diagnostic => diagnostic.Id).Order());
    }
}
