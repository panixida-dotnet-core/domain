namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "DistinctBy retains indexed writes made by its key selector")]
    [InlineData("public object Get() => new[] { new object[] { 1 } }.DistinctBy(values => { values[0] = _items; return 0; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { new object[] { 1 } }.DistinctBy(values => { values[0] = _items; return false; }).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { new object[] { _items } }.DistinctBy(values => { values[0] = 1; return false; }).Select(values => values[0]).ToImmutableArray();", false)]
    [InlineData("public object Get() => new[] { new object[] { _items, 1 } }.DistinctBy(values => { values[0] = 2; return 0; }).Select(values => values[1]).ToImmutableArray();", false)]
    [InlineData("public object Get(bool write) => new[] { new object[] { 1 } }.DistinctBy(values => { if (write) { values[0] = _items; } return 0; }).Where(_ => true).Select(values => values[0]).ToImmutableArray();", true)]
    [InlineData("public object Get() => new[] { new object[] { 1 } }.DistinctBy(values => { values[0] = _items; return 0; }).Select(values => values[0]).First();", true)]
    public Task Analyze_Should_PreserveDistinctKeyWrites(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
