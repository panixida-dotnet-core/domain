namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
    private const string StaticFieldSource = "internal static class Sample { private static int _value = 1; public static int Get() => _value; }";

    [Theory(DisplayName = "Static field fixes preserve valid initialization and reads")]
    [InlineData(StaticFieldSource, "private static readonly int _value")]
    [InlineData(StaticFieldSource + " internal static class Consumer { public static int Read() => Sample.Get(); }",
        "private static readonly int _value")]
    [InlineData("internal static class Sample { private static int _value; static Sample() => _value = 1; }",
        "private static readonly int _value")]
    public Task StaticFieldFix_Should_PreserveState_When_TheFieldCanBeReadonly(string source, string expected) =>
        AssertSafeArchitectureFixAsync("PDOMAIN020", source, expected);

    [Theory(DisplayName = "Static field fixes skip changes that could alter existing behavior")]
    [InlineData("internal static class Sample { public static int Value = 1; }")]
    [InlineData("internal static class Sample { private static int _value; public static void Reset() => _value = 0; }")]
    [InlineData("internal static class Sample { private static int _value = 1; public static int Read() => _value; " +
        "public static void Reset() => typeof(Sample).GetField(nameof(_value), System.Reflection.BindingFlags.Static | " +
        "System.Reflection.BindingFlags.NonPublic)!.SetValue(null, 0); }")]
    [InlineData("internal static class Sample { private static int[] _items = []; }")]
    [InlineData("internal static class Sample { public static int Value { get; private set; } }")]
    public Task StaticFieldFix_Should_SkipUnsafeEdits_When_StateWouldChange(string source) =>
        AssertUnsafeArchitectureFixAsync("PDOMAIN020", source);
}
