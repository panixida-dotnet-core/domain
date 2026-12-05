using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string DomainAssembly = "Sample.Domain";
    private const string DomainClassRule = "PDOMAIN018";
    private const string DomainConstructorRule = "PDOMAIN021";
    private static readonly string[] UnsealedClasses = ["FileLocal", "Nested", "NestedRecord", "Outer"];

    [Theory(DisplayName = "Concrete classes must be sealed in Domain assemblies")]
    [InlineData(DomainAssembly, true)]
    [InlineData("Sample.Application", false)]
    [InlineData("Sample.Domain.Tests", false)]
    [InlineData("Sample.domain", false)]
    [InlineData(null, false)]
    public async Task ClassSealing_Should_CheckConcreteClasses_When_AssemblyIsDomain(string? assembly, bool expected)
    {
        const string source = """
            public class Outer
            {
                internal class Nested;
                private record NestedRecord;
                private abstract class Abstract;
                private static class Static;
                private sealed class Sealed;
                private enum Enum { Zero }
                private struct Struct;
                private interface Interface;
                private delegate void Delegate();
            }
            file class FileLocal;
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source).WithAssemblyName(assembly), checkCompilation: assembly is not null);

        if (expected)
        {
            var token = TestContext.Current.CancellationToken;
            Assert.Equal(UnsealedClasses,
                diagnostics.Select(item => item.Location.SourceTree!.GetText(token).ToString(item.Location.SourceSpan)).Order());
            Assert.All(diagnostics, diagnostic => Assert.Equal(DomainClassRule, diagnostic.Id));
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Theory(DisplayName = "Sealing diagnostics do not repeat existing domain value diagnostics")]
    [InlineData("class Message : ValueObject { private Message() { } " + ValueObjectEquality + " }", "PDOMAIN007")]
    [InlineData("class Message(int id, string name) : Enumeration<Message>(id, name);", "PDOMAIN008")]
    [InlineData("record Message : DomainEvent;", "PDOMAIN009")]
    [InlineData("class Message : IStronglyTypedId { private Message() { } public Guid Value => Guid.Empty; }", "PDOMAIN010")]
    public async Task ClassSealing_Should_UseExistingRule_When_DomainValueIsUnsealed(string source, string rule)
    {
        var compilation = CreateCompilation(Imports + "\n" + source, DomainAssembly);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Single(diagnostics, diagnostic => diagnostic.Id == rule);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == DomainClassRule);
    }

    [Fact(DisplayName = "Sealing applies even when a domain value also implements a collection")]
    public async Task ClassSealing_Should_ReportDistinctIssue_When_ExistingRuleReportsACollection()
    {
        const string source = """
            record CollectionEvent : DomainEvent, IEnumerable<int>
            {
                public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source, DomainAssembly));

        Assert.Equal(["PDOMAIN009", DomainClassRule], diagnostics.Select(item => item.Id).Order());
    }

    [Theory(DisplayName = "Constructors are checked for concrete domain objects and scoped to Domain")]
    [InlineData(DomainAssembly, 6)]
    [InlineData("Sample.Infrastructure", 0)]
    public async Task ConstructorPrivacy_Should_CheckAllDeclaredShapes_When_AnalyzingDomainObjects(string assembly, int count)
    {
        const string source = """
            public sealed class Explicit : IEntity
            {
                public Explicit() { }
                internal Explicit(int value) { }
                private Explicit(string value) { }
            }
            public sealed class Primary(int id) : IEntity { public int Id => id; }
            public sealed class Implicit : IEntity;
            internal sealed class Root : IAggregateRoot
            {
                public Root() { }
                public IReadOnlyCollection<DomainEvent> GetDomainEvents() => [];
                public void ClearDomainEvents() { }
            }
            internal sealed class Wrapped<T> : Enumeration<Wrapped<T>>
            {
                internal Wrapped(int id, string name) : base(id, name) { }
            }
            internal sealed class PrivateValue : ValueObject
            {
                private PrivateValue() { }
                protected override IEnumerable<object?> GetEqualityComponents() => [];
            }
            public abstract class Abstract : IEntity;
            public sealed class Normal;
            public sealed record Event : DomainEvent;
            public sealed class Ident : IStronglyTypedId, IEntity { public Ident() { } public Guid Value => Guid.Empty; }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source, assembly));

        Assert.Equal(count, diagnostics.Count(diagnostic => diagnostic.Id == DomainConstructorRule));
        Assert.Single(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN014");
    }
}
