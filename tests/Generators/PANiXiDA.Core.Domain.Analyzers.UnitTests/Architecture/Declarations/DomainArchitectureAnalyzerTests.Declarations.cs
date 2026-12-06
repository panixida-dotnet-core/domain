namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Value object and enumeration properties must have only a public getter")]
    [InlineData("public int Value { get; }", false)]
    [InlineData("public static int Value { get; }", false)]
    [InlineData("public int Value { get; private init; }", true)]
    [InlineData("public int Value { get; private set; }", true)]
    [InlineData("private int Value { get; }", true)]
    [InlineData("public int Value { private get; init; }", true)]
    [InlineData("public static int Value { get; private set; }", true)]
    [InlineData("public int Value { set { } }", true)]
    public async Task ValueProperties_Should_CheckAccessors_When_Declared(string member, bool reports)
    {
        await CheckRuleAsync($"public sealed class Sample : ValueObject {{ {member} {ValueObjectEquality} }}", "PDOMAIN013", reports);
        await CheckRuleAsync($"public sealed class Sample() : Enumeration<Sample>(1, \"sample\") {{ {member} }}", "PDOMAIN013", reports);
    }

    [Fact(DisplayName = "Value properties inspect visible inherited instance accessors from metadata")]
    public async Task ValueProperties_Should_IncludeInheritedInstanceMembers_When_FromMetadata()
    {
        var reference = EmitReference(Imports + """

            public abstract class Parent : ValueObject
            {
                public int Exposed { get; private init; }
                private int Hidden { get; init; }
                public static int StaticBase { get; private set; }
                public virtual int Overridden { get; init; }
            }
            """);
        var compilation = CreateCompilation("using System.Collections.Generic; public sealed class Child : Parent { " + ValueObjectEquality + " }", references: References.Add(reference));

        var diagnostics = await AnalyzeAsync(compilation);
        var properties = diagnostics.Where(diagnostic => diagnostic.Id == "PDOMAIN013").ToArray();

        Assert.Equal(2, properties.Length);
        Assert.Contains(properties, diagnostic => diagnostic.GetMessage().Contains("Exposed", StringComparison.Ordinal));
        Assert.Contains(properties, diagnostic => diagnostic.GetMessage().Contains("Overridden", StringComparison.Ordinal));
    }

    [Theory(DisplayName = "Identifier constructor and accessor checks mirror the declared instance scope")]
    [InlineData("public int Extra { get; }", false)]
    [InlineData("public int Extra { get; private init; }", true)]
    [InlineData("private int Extra { get; }", true)]
    [InlineData("public static int Extra { get; set; }", false)]
    public async Task IdentifierProperties_Should_IgnoreStaticMembers_When_Declared(string member, bool reports)
    {
        await CheckRuleAsync($"public readonly partial struct Sample : IStronglyTypedId {{ public Guid Value {{ get; }} {member} }}", "PDOMAIN015", reports);
    }

    [Theory(DisplayName = "Only declared non-private identifier constructors are flagged")]
    [InlineData("", false)]
    [InlineData("private Sample(Guid value) { }", false)]
    [InlineData("internal Sample(Guid value) { }", true)]
    [InlineData("public Sample(Guid value) { }", true)]
    [InlineData("public Sample() { }", true)]
    [InlineData("static Sample() { }", false)]
    public async Task IdentifierConstructors_Should_OnlyInspectDeclaredInstanceConstructors_When_ValueType(
        string constructor, bool reports)
    {
        await CheckRuleAsync($"public readonly struct Sample : IStronglyTypedId {{ public Guid Value {{ get; }} {constructor} }}", "PDOMAIN014", reports);
    }

    [Fact(DisplayName = "Identifier constructor checks include positional records and implicit class constructors")]
    public async Task IdentifierConstructors_Should_RejectPublicSynthesizedConstructors_When_Present()
    {
        const string source = """
            public sealed class ClassId : IStronglyTypedId { public Guid Value { get; } }
            public readonly record struct StructId(Guid Value) : IStronglyTypedId;
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + "\n" + source));

        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.Id == "PDOMAIN014"));
        Assert.Single(diagnostics, diagnostic => diagnostic.Id == "PDOMAIN015");
    }

    [Fact(DisplayName = "Overridden and hidden properties use the same hierarchy scope as reflection")]
    public async Task ValueProperties_Should_RespectHideBySignature_When_ShadowingInheritedProperties()
    {
        var reference = EmitReference(Imports + """

            public abstract class Parent : ValueObject
            {
                public virtual object Covariant => new();
                public int Hidden { get; init; }
                public object Different { get; init; } = new();
                public int StaticHidesInstance { get; init; }
                public int this[int index] { get => 0; init { } }
                public int this[string label] { get => 0; init { } }
                public int this[int first, int second] { get => 0; init { } }
            }
            """);
        var source = $$"""
            public sealed class Child : Parent
            {
                public override string Covariant => "";
                public new int Hidden => 0;
                public new int Different => 0;
                public new static int StaticHidesInstance => 0;
                public new int this[int index] => 0;
                {{ValueObjectEquality}}
            }
            """;

        var compilation = CreateCompilation(Imports + "\n" + source, references: References.Add(reference));
        var diagnostics = await AnalyzeAsync(compilation);
        var properties = diagnostics.Where(diagnostic => diagnostic.Id == "PDOMAIN013").ToArray();

        Assert.Equal(4, properties.Length);
        Assert.Contains(properties, diagnostic => diagnostic.GetMessage().Contains("Different", StringComparison.Ordinal));
        Assert.Contains(properties, diagnostic => diagnostic.GetMessage().Contains("StaticHidesInstance", StringComparison.Ordinal));
        Assert.DoesNotContain(properties, diagnostic => diagnostic.GetMessage().Contains("Hidden", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Abstract domain values defer instance immutability checks to concrete descendants")]
    public async Task ImmutableState_Should_DeferAbstractRoots_When_OnlyAnAbstractDeclarationExists()
    {
        var diagnostics = await AnalyzeAsync(CreateCompilation(Imports + """

            public abstract class FutureValue : ValueObject { private int _count; }
            public abstract class FutureChoice : Enumeration<FutureChoice>
            {
                protected FutureChoice() : base(1, "future") { }
                private int _count;
            }
            """));

        Assert.Empty(diagnostics);
    }

    [Fact(DisplayName = "A record class ID can expose get-only properties with a private constructor")]
    public async Task IdentifierProperties_Should_IgnoreSynthesizedEqualityContract_When_IdentifierIsARecordClass()
    {
        const string source = """
            public sealed record Sample : IStronglyTypedId
            {
                private Sample(Guid value) => Value = value;
                public Guid Value { get; }
                public static Sample New() => new(Guid.NewGuid());
            }
            """;

        Assert.Empty(await AnalyzeAsync(CreateCompilation(Imports + "\n" + source)));
    }
}
