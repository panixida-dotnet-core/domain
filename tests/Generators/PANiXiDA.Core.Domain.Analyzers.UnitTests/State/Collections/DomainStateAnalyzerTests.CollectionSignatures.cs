using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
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
}
