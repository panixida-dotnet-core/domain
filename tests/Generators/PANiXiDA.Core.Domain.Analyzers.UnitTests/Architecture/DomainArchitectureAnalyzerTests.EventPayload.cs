using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string EventPayloadRule = "PDOMAIN019";
    private const string EventPayloadSetting = "pdomain.require_scalar_event_payload";
    private static readonly string[] HiddenPayloadMembers =
        ["_hidden", "PrivateMetadataValue", "MetadataValue", "PrivateValue", "InternalValue", "Property"];

    [Theory(DisplayName = "Scalar event payload checks can be enabled without changing immutability checks")]
    [InlineData(DomainAssembly, true, true)]
    [InlineData(DomainAssembly, false, false)]
    [InlineData("Sample.Application", true, false)]
    public async Task EventPayload_Should_RequireAnOptIn_When_AnImmutableCollectionIsUsed(string assembly, bool optIn, bool reports)
    {
        const string source = "public sealed record Message(ImmutableArray<int> Values) : DomainEvent;";
        var compilation = CreateCompilation(Imports + "\n" + source, assembly);
        var options = optIn ? new AnalyzerOptions([], new TestProjectOptions(EventPayloadSetting)) : null;

        var diagnostics = await AnalyzeAsync(compilation, options: options);

        Assert.Equal(reports, diagnostics.Any(issue => issue.Id == EventPayloadRule));
        Assert.DoesNotContain(diagnostics, issue => issue.Id == "PDOMAIN009");
    }

    [Theory(DisplayName = "Scalar payload checks use author declarations and support global configuration")]
    [InlineData("Generated/Message.cs")]
    [InlineData("Message.g.cs")]
    public async Task EventPayload_Should_UseGlobalConfiguration_When_FirstPartialDeclarationIsGenerated(string generatedPath)
    {
        const string generated = """
            public abstract record Payload : DomainEvent
            {
                public ImmutableArray<int> Values => [];
            }

            public sealed partial record Message : Payload
            {
                public ImmutableArray<int> GeneratedValues => [];
            }
            """;
        const string authored = "public sealed partial record Message;";
        var token = TestContext.Current.CancellationToken;
        var compilation = CreateCompilation(Imports + "\n" + generated, DomainAssembly, generatedPath)
            .AddSyntaxTrees(CSharpSyntaxTree.ParseText(authored, path: "Message.cs", cancellationToken: token));
        var options = new AnalyzerOptions([], new TestProjectOptions(EventPayloadSetting, globalOnly: true));

        var diagnostics = await AnalyzeAsync(compilation, options: options);

        var payload = diagnostics.Where(issue => issue.Id == EventPayloadRule).ToArray();
        Assert.Equal(2, payload.Length);
        Assert.Contains(payload, issue => issue.GetMessage().Contains("Payload.Values", StringComparison.Ordinal));
        Assert.Contains(payload, issue => issue.GetMessage().Contains("Message.GeneratedValues", StringComparison.Ordinal));
        Assert.All(payload, issue => Assert.Equal("Message.cs", issue.Location.SourceTree!.FilePath));
    }

    [Theory(DisplayName = "Only reflection-compatible scalars and their nullable forms are valid event payloads")]
    [InlineData("bool", true)]
    [InlineData("byte", true)]
    [InlineData("sbyte", true)]
    [InlineData("short", true)]
    [InlineData("ushort", true)]
    [InlineData("int", true)]
    [InlineData("uint", true)]
    [InlineData("long", true)]
    [InlineData("ulong", true)]
    [InlineData("nint", true)]
    [InlineData("nuint", true)]
    [InlineData("float", true)]
    [InlineData("double", true)]
    [InlineData("decimal", true)]
    [InlineData("char", true)]
    [InlineData("string?", true)]
    [InlineData("Guid", true)]
    [InlineData("DateTime", true)]
    [InlineData("DateTimeOffset", true)]
    [InlineData("DateOnly", true)]
    [InlineData("TimeOnly", true)]
    [InlineData("TimeSpan", true)]
    [InlineData("DayOfWeek", true)]
    [InlineData("int?", true)]
    [InlineData("Guid?", true)]
    [InlineData("DateTimeOffset?", true)]
    [InlineData("DayOfWeek?", true)]
    [InlineData("Id", false)]
    [InlineData("Id?", false)]
    [InlineData("DomainValue", false)]
    [InlineData("Entity", false)]
    [InlineData("object", false)]
    [InlineData("Uri", false)]
    [InlineData("ImmutableData", false)]
    [InlineData("int[]", false)]
    [InlineData("List<int>", false)]
    [InlineData("IReadOnlyCollection<int>", false)]
    [InlineData("ImmutableArray<int>", false)]
    [InlineData("ImmutableArray<DomainValue>", false)]
    [InlineData("FrozenSet<int>", false)]
    [InlineData("FrozenDictionary<int, string>", false)]
    public async Task EventPayload_Should_UseSubstitutedMemberTypes_When_InheritingAClosedEvent(string type, bool scalar)
    {
        var source = Imports + "\n" + Identifier + "\n" + $$"""
            public sealed class DomainValue : ValueObject
            {
                private DomainValue() { }
                {{ValueObjectEquality}}
            }
            public sealed class Entity : IEntity { private Entity() { } }
            public sealed record ImmutableData(int Value);
            public abstract record Payload<T>(T Value) : DomainEvent;
            public sealed record Message : Payload<{{type}}>
            {
                public Message({{type}} value) : base(value) { }
            }
            """;
        var options = new AnalyzerOptions([], new TestProjectOptions(EventPayloadSetting));

        var diagnostics = await AnalyzeAsync(CreateCompilation(source, DomainAssembly), options: options);

        var payload = diagnostics.Where(item => item.Id == EventPayloadRule).ToArray();
        if (scalar)
        {
            Assert.Empty(payload);
        }
        else
        {
            var issue = Assert.Single(payload);
            Assert.Contains("Value", issue.GetMessage(), StringComparison.Ordinal);
            Assert.Equal("Message", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        }
    }

    [Fact(DisplayName = "Event payload diagnostics identify hidden fields and public computed properties")]
    public async Task EventPayload_Should_CheckPrivateAndMetadataFields_When_NoPublicPropertyExposesThem()
    {
        const string metadata = """
            public abstract record AtRest<T> : DomainEvent
            {
                private readonly T _hidden = default!;
                private T PrivateMetadataValue { get; } = default!;
                public T MetadataValue { get; } = default!;
            }
            """;
        const string source = """
            public sealed record Message : AtRest<ImmutableArray<int>>
            {
                private ImmutableArray<int> PrivateValue { get; } = [];
                internal readonly ImmutableArray<int> InternalValue = [];
                public ImmutableArray<int> Property => [];
                private ImmutableArray<int> Computed => [];
                public static ImmutableArray<int> Factory => [];
            }
            public abstract record Abstract : AtRest<ImmutableArray<int>>;
            """;
        var reference = EmitReference(Imports + "\n" + metadata);
        var compilation = CreateCompilation(Imports + "\n" + source, DomainAssembly, references: References.Add(reference));
        var options = new AnalyzerOptions([], new TestProjectOptions(EventPayloadSetting));

        var diagnostics = await AnalyzeAsync(compilation, options: options);

        var payload = diagnostics.Where(item => item.Id == EventPayloadRule).ToArray();
        Assert.Equal(6, payload.Length);
        Assert.All(HiddenPayloadMembers, member =>
            Assert.Single(payload, item => item.GetMessage().Contains($".{member}'", StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "Metadata fields remain visible when their generated names do not identify a matching property")]
    [InlineData("MissingMember")]
    [InlineData("AlternateType")]
    [InlineData("StaticPayload")]
    public async Task EventPayload_Should_ReportMetadataField_When_ItsBackingPropertyDoesNotMatch(string name)
    {
        const string metadata = """
            public abstract record AtRest<T> : DomainEvent
            {
                public T MetadataValue { get; } = default!;
                public long AlternateType => 0;
                public static T StaticPayload => default!;
            }
            """;
        const string source = "public sealed record Message : AtRest<ImmutableArray<int>>;";
        var token = TestContext.Current.CancellationToken;
        using var stream = new MemoryStream();
        Assert.True(CreateCompilation(Imports + "\n" + metadata, "EventMetadata").Emit(stream, cancellationToken: token).Success);
        var image = stream.ToArray();
        var oldName = Encoding.UTF8.GetBytes("<MetadataValue>k__BackingField");
        var newName = Encoding.UTF8.GetBytes($"<{name}>k__BackingField");
        var offset = image.AsSpan().IndexOf(oldName);
        Assert.True(offset >= 0);
        Assert.Equal(oldName.Length, newName.Length);
        newName.CopyTo(image.AsSpan(offset, oldName.Length));
        var compilation = CreateCompilation(Imports + "\n" + source, DomainAssembly,
            references: References.Add(MetadataReference.CreateFromImage(image)));
        var options = new AnalyzerOptions([], new TestProjectOptions(EventPayloadSetting));

        var diagnostics = await AnalyzeAsync(compilation, options: options);

        var payload = diagnostics.Where(item => item.Id == EventPayloadRule).ToArray();
        Assert.Equal(2, payload.Length);
        Assert.Contains(payload, item => item.GetMessage().Contains($"<{name}>k__BackingField", StringComparison.Ordinal));
    }
}
