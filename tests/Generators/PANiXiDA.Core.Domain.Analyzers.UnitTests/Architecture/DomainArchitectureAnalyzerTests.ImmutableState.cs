namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Immutable state diagnostics identify the affected domain concept")]
    [InlineData("public sealed class Sample : ValueObject", "PDOMAIN007")]
    [InlineData("public sealed class Sample() : Enumeration<Sample>(1, \"sample\")", "PDOMAIN008")]
    [InlineData("public sealed record Sample : DomainEvent", "PDOMAIN009")]
    [InlineData("public struct Sample : IStronglyTypedId", "PDOMAIN010")]
    public async Task ImmutableState_Should_ReportPrivateFields_When_Writable(string declaration, string rule)
    {
        var extraMember = rule switch
        {
            "PDOMAIN007" => ValueObjectEquality,
            "PDOMAIN010" => "public Guid Value { get; }",
            _ => ""
        };
        var source = Imports + $"\n{declaration} {{ private int _count; {extraMember} }}";

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        var diagnostic = Assert.Single(diagnostics, candidate => candidate.Id == rule);
        Assert.Contains("_count", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("readonly", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Immutable events validate fields and collection arguments recursively")]
    [InlineData("DayOfWeek", true)]
    [InlineData("DateOnly", true)]
    [InlineData("Guid?", true)]
    [InlineData("FrozenDictionary<Guid, ImmutableArray<DateTimeOffset>>", true)]
    [InlineData("ImmutableArray<ImmutableArray<TimeSpan>>", true)]
    [InlineData("ImmutableArray<Editable>", false)]
    [InlineData("ImmutableDictionary<Editable, int>", false)]
    [InlineData("FrozenDictionary<int, Editable>", false)]
    [InlineData("List<int>", false)]
    [InlineData("int[]", false)]
    [InlineData("IReadOnlyList<int>", false)]
    [InlineData("ReadOnlyCollection<int>", false)]
    [InlineData("ReadOnlyMemory<int>", false)]
    [InlineData("Memory<int>", false)]
    [InlineData("IAsyncEnumerable<int>", false)]
    [InlineData("object", false)]
    [InlineData("Open", false)]
    [InlineData("Cycle", true)]
    [InlineData("Stable<string>", true)]
    [InlineData("Wrapped<int>", true)]
    [InlineData("Node<Node<int>>", true)]
    [InlineData("Node<ImmutableArray<Node<int>>>", true)]
    [InlineData("Expanding<int>", false)]
    [InlineData("ValueTuple<int, int>", false)]
    public async Task ImmutableState_Should_CheckNestedTypes_When_StateIsReadonly(string type, bool valid)
    {
        var source = $$"""
            public sealed record Sample({{type}} Value) : DomainEvent;
            public sealed class Editable { private int _mutable; }
            public class Open;
            public sealed class Cycle { public Cycle? Next { get; init; } }
            public sealed class Stable<T> { public Stable<int>? Next { get; init; } }
            public sealed class Wrapped<T> { public Wrapped<List<int>>? Next { get; init; } }
            public sealed class Node<T> { private readonly T _value; }
            public sealed class Expanding<T> { private readonly Expanding<List<T>>? _nested; }
            """;

        await CheckRuleAsync(source, "PDOMAIN009", !valid);
    }

    [Theory(DisplayName = "Immutable events accept init and readonly references but reject mutation")]
    [InlineData("public int Value { get; private set; }", true)]
    [InlineData("public int Value { get; init; }", false)]
    [InlineData("private static int _counter; public ref int Read() => ref _counter;", true)]
    [InlineData("private static int _counter; public ref int Value => ref _counter;", true)]
    [InlineData("private static int _counter; public ref readonly int Read() => ref _counter;", false)]
    [InlineData("private static int _counter; public ref readonly int Value => ref _counter;", false)]
    [InlineData("public static int Value { get; set; }", false)]
    public async Task ImmutableState_Should_RespectInstanceAccessors_When_EventsDeclareMembers(string members, bool reports)
    {
        await CheckRuleAsync($"public sealed record Sample : DomainEvent {{ {members} }}", "PDOMAIN009", reports);
    }

    [Fact(DisplayName = "Private inherited and nested fields from metadata are inspected")]
    public async Task ImmutableState_Should_InspectMetadataFields_When_UsedByConcreteEvent()
    {
        var reference = EmitReference(Imports + """

            public abstract record Parent : DomainEvent
            {
                private readonly Payload _payload = new();
                private Guid _identifier;
            }

            internal sealed class Payload
            {
                private int _count;
            }
            """);
        var compilation = CreateCompilation("public sealed record Child : Parent;", references: References.Add(reference));

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("PDOMAIN009", diagnostic.Id);
            Assert.Equal("Child", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        });
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage().Contains("_identifier", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => diagnostic.GetMessage().Contains("_count", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Immutable state checks non-sealed concrete types and ignores abstract roots alone")]
    public async Task ImmutableState_Should_RejectOpenConcreteTypes_When_DomainEventCanBeDerived()
    {
        const string source = """
            public abstract record Unused : DomainEvent { private int _count; }
            public record OpenEvent : DomainEvent;
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source));

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("OpenEvent", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Equal("PDOMAIN009", diagnostic.Id);
    }

    [Theory(DisplayName = "Primary constructor captures are checked as stored state")]
    [InlineData("public int Count => changeable.Count;", true)]
    [InlineData("public int Count { get; } = changeable.Count;", false)]
    public async Task ImmutableState_Should_AccountForPrimaryConstructorCapture_When_ParameterOutlivesConstructor(
        string member, bool reports)
    {
        await CheckRuleAsync($"public sealed class Sample(List<int> changeable) : ValueObject {{ {member} {ValueObjectEquality} }}", "PDOMAIN007", reports);
    }

    [Fact(DisplayName = "Every matching immutable domain rule is applied")]
    public async Task ImmutableState_Should_ApplyEachRule_When_AValueObjectAlsoImplementsIdentifier()
    {
        var source = $$"""
            public sealed class Sample : ValueObject, IStronglyTypedId
            {
                private int _mutable;
                private Sample() { }
                public Guid Value { get; }
                {{ValueObjectEquality}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source));

        Assert.Equal(["PDOMAIN007", "PDOMAIN010"], diagnostics.Select(diagnostic => diagnostic.Id).Order());
    }

    [Fact(DisplayName = "Open generic state must itself establish an immutable payload")]
    public async Task ImmutableState_Should_ReportOpenPayloadType_When_ItHasNoImmutableContract()
    {
        await CheckRuleAsync("public sealed record Sample<T>(T Value) : DomainEvent;", "PDOMAIN009", reports: true);
    }
}
