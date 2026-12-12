namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    [Theory(DisplayName = "Recursive immutable state covers the reflection fixture shapes")]
    [InlineData("PublicSetterState", "must not declare a setter")]
    [InlineData("PrivateSetterState", "must not declare a setter")]
    [InlineData("PublicFieldState", "must be readonly")]
    [InlineData("ReadOnlyMutableFieldState", "must not declare a setter")]
    [InlineData("InheritedPrivateFieldState", "must be readonly")]
    [InlineData("MutableStructState", "must not declare a setter")]
    [InlineData("RecursiveMutableState", "must not declare a setter")]
    [InlineData("BorrowedReferenceState", "must not return a writable reference")]
    [InlineData("ReadOnlyFieldState", null)]
    [InlineData("PublicInitState", null)]
    [InlineData("ReadOnlyStructState", null)]
    [InlineData("ReadOnlyReferenceState", null)]
    [InlineData("RecursiveImmutableState", null)]
    [InlineData("int?", null)]
    public async Task ImmutableState_Should_MatchReflectionCases_When_StateShapeVaries(string type, string? violation)
    {
        var declaration = $"public sealed record Sample({type} State) : DomainEvent;";
        var compilation = CreateCompilation(Imports + "\n" + StateShapes + "\n" + declaration);

        var diagnostics = await AnalyzeAsync(compilation);

        if (violation is null)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal(EventImmutabilityRule, diagnostic.Id);
            Assert.Contains(violation, diagnostic.GetMessage(), StringComparison.Ordinal);
        }
    }

    private const string StateShapes = """
        public static class MutableStaticState
        {
            public static readonly int[] Values = [1, 2];
        }

        public sealed class PublicSetterState
        {
            public int Value { get; set; }
        }

        public sealed class PublicInitState
        {
            public int Value { get; init; }
        }

        public sealed class PublicFieldState
        {
            public int Value = 1;
        }

        public sealed class PrivateSetterState
        {
            public int Value { get; private set; }
        }

        public sealed class ReadOnlyFieldState
        {
            public readonly int Value = 1;
        }

        public sealed class ReadOnlyReferenceState
        {
            private readonly int _value = 1;

            public ref readonly int Value => ref _value;
        }

        public sealed class BorrowedReferenceState
        {
            private readonly int _index = 1;

            public ref int Value => ref MutableStaticState.Values[_index];
        }

        public sealed class ReadOnlyMutableFieldState
        {
            public readonly MutableCollectionElement Value = new();
        }

        public abstract class PrivateFieldStateBase
        {
            private int _value;

            public int Value => ++_value;
        }

        public sealed class InheritedPrivateFieldState : PrivateFieldStateBase;

        public struct MutableStructState
        {
            public int Value { get; set; }
        }

        public readonly record struct ReadOnlyStructState(int Value);

        public sealed record RecursiveImmutableState
        {
            public RecursiveImmutableState? Next { get; init; }
        }

        public sealed record RecursiveMutableState
        {
            public RecursiveMutableState? Next { get; init; }
            public int Value { get; set; }
        }

        public sealed record ImmutableCollectionElement(int Value);

        public sealed class MutableCollectionElement
        {
            public int Value { get; set; }
        }
        """;
}
