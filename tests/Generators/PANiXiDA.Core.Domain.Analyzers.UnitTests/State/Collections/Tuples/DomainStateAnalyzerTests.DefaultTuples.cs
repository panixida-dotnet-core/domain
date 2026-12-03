namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    [Theory(DisplayName = "Default tuple fields use their zero-initialized values")]
    [InlineData("public object Get() { (int, List<Id>?) pair = default; return pair; }", false)]
    [InlineData("public object Get() => default((int, List<Id>?));", false)]
    [InlineData("public object Get<T>() => default((int, T));", false)]
    [InlineData("public object? Get() => default((int, List<Id>?)).Item2;", false)]
    [InlineData("public void Get(out object? item) => (item, _) = default((List<Id>?, int));", false)]
    [InlineData("public void Get(out object? item) => (item, _) = default(Values); private readonly struct Values { public void Deconstruct(out object? item, out int count) { item = null; count = 0; } }", false)]
    [InlineData("public void Get(out object? item) { (List<Id>?, int) pair = default; (item, _) = pair; }", false)]
    [InlineData("public object Get() { (int, List<Id>?) pair = default; pair.Item2 = _items; return pair; }", true)]
    [InlineData("public object Get() { (int, (int, List<Id>?)) pair = default; pair.Item2.Item2 = _items; return pair; }", true)]
    [InlineData("public object Get() { (int, (int, List<Id>?)) pair = default; pair.Item2.Item2 = _items; pair.Item2 = default; return pair; }", false)]
    [InlineData("public object Get() { (int, object?) pair = default; pair.Item2 ??= _items; return pair; }", true)]
    [InlineData("public object Get() { (int?, object?) pair = default; pair.Item2 ??= 1; pair.Item2 ??= _items; return pair; }", false)]
    public Task Analyze_Should_UseDefaultFieldValues_When_ReadingTuples(string member, bool reports)
    {
        return CheckReturnedCollectionAsync(member, reports);
    }
}
