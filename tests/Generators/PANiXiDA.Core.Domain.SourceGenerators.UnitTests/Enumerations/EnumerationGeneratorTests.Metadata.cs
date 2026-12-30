using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Emit;

using PANiXiDA.Core.Domain.Enumerations;

namespace PANiXiDA.Core.Domain.SourceGenerators.UnitTests.Enumerations;

public sealed partial class EnumerationGeneratorTests
{
    [Fact(DisplayName = "A referenced enumeration exposes constant IDs, labels and ranks without executing domain code")]
    public void Generate_WithPartialDeclarations_ExportsMetadataInReferenceAssembly()
    {
        var compilation = CreateCompilation("""
            namespace Example;
            public sealed partial class Status : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>
            {
                public static readonly Status First = new(42, nameof(First), Label, -2);
                public static readonly Status Second = new Status(2, nameof(Second), rank: 0);
                private Status(int id, string name, string? displayName = null, int? rank = null)
                    : base(id, name, rank) => DisplayName = displayName;
                public string? DisplayName { get; }
            }
            """, """
            namespace Example;
            public sealed partial class Status
            {
                private const string Label = "Первый \"статус\"\n";
                public static readonly Status @class = new(displayName: nameof(First), name: "Other", id: 3);
                public static readonly Status Last = new(0, nameof(Last));
                public static readonly Status Small = (new Status(-5, nameof(Small), rank: (short)6));
            }
            """);

        var (_, domain) = Generate(compilation);
        using var stream = new MemoryStream();
        var result = domain.Emit(stream, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false),
            cancellationToken: TestContext.Current.CancellationToken);
        result.Success.Should().BeTrue(string.Join(Environment.NewLine, result.Diagnostics));
        var consumer = CreateCompilation("").WithAssemblyName("Example.Application")
            .AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

        var metadata = ReadMetadata(consumer);
        metadata.Should().BeEquivalentTo(new Dictionary<string, (int?, string?, int?)>
        {
            ["First"] = (42, "Первый \"статус\"\n", -2),
            ["Second"] = (2, null, 0),
            ["class"] = (3, "First", null),
            ["Last"] = (0, null, null),
            ["Small"] = (-5, null, 6)
        });
    }

    [Fact(DisplayName = "Only independently known arguments on declared readonly values are exported")]
    public void Generate_WithRuntimeArguments_OmitsOnlyUnavailableMetadata()
    {
        var compilation = CreateCompilation("""
            namespace Example;
            public sealed partial class Status(int id, string name, string displayName, int? rank)
                : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>(id, name, rank)
            {
                public string DisplayName { get; } = displayName;
                public static readonly Status Label = new(System.Environment.TickCount, "Label", "Known", null);
                public static readonly Status RankOnly = new(
                    System.Environment.TickCount, "RankOnly", System.Environment.MachineName, 4 + 5);
                public static readonly Status Unknown = new(
                    System.Environment.TickCount, "Unknown", System.Environment.MachineName, System.Environment.TickCount);
                public static readonly Status Alias = Label;
                public static readonly Status Late;
                public static Status Mutable = new(4, "Mutable", "Mutable", 1);
                private static readonly Status Hidden = new(5, "Hidden", "Hidden", 2);
                public static readonly object Boxed = new Status(6, "Boxed", "Boxed", 3);
                static Status() => Late = new(7, "Late", "Late", 4);
            }
            """);

        var (_, output) = Generate(compilation);

        AssertCompiles(output);
        ReadMetadata(output).Should().BeEquivalentTo(new Dictionary<string, (int?, string?, int?)>
        {
            ["Label"] = (null, "Known", null),
            ["RankOnly"] = (null, null, 9)
        });
    }

    [Fact(DisplayName = "Enumeration metadata uses the bound constructor including its optional parameter defaults")]
    public void Generate_WithOverloads_UsesBoundParameters()
    {
        var compilation = CreateCompilation("""
            namespace Example;
            public sealed partial class Status : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>
            {
                public static readonly Status First = new(1);
                public static readonly Status Second = new(2, "Label");
                public static readonly Status Third = new(3, 12L);
                public static readonly Status Fourth = new(4, displayName: true);
                public static readonly Status Fifth = new(5L, "Other");
                public static readonly Status Default = new();
                private Status(int id = 20 + 1, int rank = 7) : base(id, "A", rank) { }
                private Status(int id, string displayName, int? rank = 1) : base(id, "B", rank) { }
                private Status(int id, long rank) : base(id, "C") { }
                private Status(int id, bool displayName) : base(id, "D") { }
                private Status(long id, string displayName) : base((int)id, "E") { }
            }
            """);

        var (_, output) = Generate(compilation);

        AssertCompiles(output);
        ReadMetadata(output).Should().BeEquivalentTo(new Dictionary<string, (int?, string?, int?)>
        {
            ["First"] = (1, null, 7),
            ["Second"] = (2, "Label", 1),
            ["Third"] = (3, null, null),
            ["Fourth"] = (4, null, null),
            ["Fifth"] = (null, "Other", null),
            ["Default"] = (21, null, 7)
        });
    }

    [Theory(DisplayName = "The generator preserves display metadata when the attribute cannot accept an ID")]
    [InlineData("")]
    [InlineData("public string? Id { get; set; }")]
    [InlineData("public int Id { get; }")]
    [InlineData("public int Id { get; private set; }")]
    public void Generate_WithUnsupportedIdProperty_OmitsId(string idProperty)
    {
        var compilation = CreateCompilation($$"""
            namespace PANiXiDA.Core.Domain.Enumerations
            {
                public abstract class Enumeration<T>(int id, string name)
                {
                    public int Id { get; } = id;
                    public string Name { get; } = name;
                }

                public sealed class EnumerationValueAttribute(string memberName, string? displayName)
                    : System.Attribute
                {
                    {{idProperty}}
                }
            }

            namespace Example
            {
                public sealed partial class Status(int id, string? displayName = null)
                    : PANiXiDA.Core.Domain.Enumerations.Enumeration<Status>(id, "Status")
                {
                    public static readonly Status First = new(1, "Label");
                    public static readonly Status Second = new(2);
                }
            }
            """).WithReferences(References.Where(reference => reference.Display != typeof(Enumeration<>).Assembly.Location));

        var (_, output) = Generate(compilation);

        AssertCompiles(output);
        ReadMetadata(output).Should().BeEquivalentTo(new Dictionary<string, (int?, string?, int?)>
        {
            ["First"] = (null, "Label", null)
        });
    }

    private static Dictionary<string, (int? Id, string? DisplayName, int? Rank)> ReadMetadata(Compilation compilation)
    {
        return compilation.GetTypeByMetadataName("Example.Status")!.GetAttributes()
            .Where(attribute => attribute.AttributeClass?.ToDisplayString() == typeof(EnumerationValueAttribute).FullName)
            .ToDictionary(attribute => (string)attribute.ConstructorArguments[0].Value!, attribute =>
            {
                var args = attribute.ConstructorArguments;
                var id = attribute.NamedArguments.Where(pair => pair.Key == nameof(EnumerationValueAttribute.Id))
                    .Select(pair => (int?)pair.Value.Value).SingleOrDefault();
                return (id, (string?)args[1].Value, args.Length == 3 ? (int?)args[2].Value : null);
            });
    }
}
