using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.Entities;
using PANiXiDA.Core.Domain.Analyzers.State;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.State;

public sealed partial class DomainStateAnalyzerTests
{
    private const string EqualListDeclaration =
        " private sealed class EqualList : List<Id> { public override bool Equals(object? other) => true; public override int GetHashCode() => 0; }";

    private const string TypedEqualityDeclarations = """
        public interface IValue : IEquatable<IValue>;
        private sealed class TypedEqualList : List<Id>, IValue { public bool Equals(IValue? other) => true; }
        private sealed class SafeValue : IValue { public bool Equals(IValue? other) => false; }
        """;

    private const string StateTypes = """
        using System;
        using System.Collections;
        using System.Collections.Frozen;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Collections.ObjectModel;
        using System.Linq;
        using System.Threading.Tasks;
        using PANiXiDA.Core.Domain.AggregateRoots;
        using PANiXiDA.Core.Domain.Entities;
        using PANiXiDA.Core.Domain.Enumerations;
        using PANiXiDA.Core.Domain.Identifiers;
        using PANiXiDA.Core.Domain.ValueObjects;

        public readonly record struct Id(Guid Value) : IStronglyTypedId;
        public sealed class Name : ValueObject
        {
            protected override IEnumerable<object?> GetEqualityComponents() => [];
        }

        public sealed class Choice() : Enumeration<Choice>(1, "choice");
        public sealed class Child() : Entity<Id>(default);
        public sealed class OtherRoot() : AggregateRoot<Id>(default);
        public sealed class RootList : List<OtherRoot>;
        public sealed class NonCopyingList : List<object>
        {
            public NonCopyingList(IEnumerable<object> ignored) { }
        }
        public sealed class RecursiveList : List<RecursiveList>;
        public sealed class ExpandingList<T> : List<ExpandingList<List<T>>>;
        public abstract class AbstractValue : ValueObject;

        public sealed class Box<T>
        {
            public Box() { }
            public Box(int capacity) { }
            public T Field = default!;
            public T Value { get; init; } = default!;
        }
        public sealed class Box
        {
            public object Field = 0;
            public object Value { get; init; } = 0;
            public object Hidden { private get; init; } = 0;
            public object WriteOnly { init { } }
            public List<object> Values { get; } = [];
            public object[] Array { get; } = new object[1];
        }
        public sealed record RecordBox(object Value)
        {
            public RecordBox(int number, __arglist) : this(number) { }
            private object _indexed = 0;
            public object Field = 0;
            public object Other { get; init; } = 0;
            public object Hidden { private get; init; } = 0;
            public object this[int index] { get => _indexed; set => _indexed = value; }
        }
        public sealed record RecordBox<T>(T Value)
        {
            public RecordBox(int _, T value) : this(value) { }
        }
        public sealed record RecordBoxWithCollection<T>(T Value)
        {
            public IReadOnlyCollection<Id> Other => new List<Id>();
        }
        public sealed record ComputedRecordBox(object Value)
        {
            public object Value { get; } = 0;
        }
        public sealed class Holder<T>
        {
            public List<T> Values { get; } = [];
            public Box<object> ConfigureAwait() => new();
            public Box<object> Add(T value) => new();
            public Box<object> AsReadOnly() => new();
            public ReadOnlySpan<object> Span => [];
            public object[] ToArray() => [];
        }

        public interface IView
        {
            IReadOnlyCollection<Id> Items { get; }
        }

        public interface IWritableValue
        {
            Id Settable { get; set; }
        }

        public interface IWritableReference
        {
            ref Id Borrow();
        }

        public sealed class CustomView
        {
            public static implicit operator ReadOnlyMemory<Id>(CustomView value) => default;
        }

        public sealed class CustomResult
        {
            public static implicit operator CustomResult(List<Id> value) => new();
            public static implicit operator CustomResult(Id value) => new();
        }

        public static class LegacyFactory
        {
            public static Box<object> Create(__arglist) => new();
        }

        public static class CollectionPayload
        {
            public static Box<T> Capture<T>(IEnumerable<T> values) => new() { Value = values.FirstOrDefault()! };
            public static Box<T> CaptureView<T>(ReadOnlySpan<T> values) => new() { Value = values.IsEmpty ? default! : values[0] };
            public static Box<T> CaptureMutableView<T>(Span<T> values) => CaptureView<T>(values);
            public static void Add(this SortedList<int, object> values, string key, object value) => values.Add(int.Parse(key), value);
        }

        [System.Runtime.CompilerServices.CollectionBuilder(typeof(PatternCollection), nameof(PatternCollection.Create))]
        public sealed class PatternCollection(object[] values)
        {
            public IEnumerator<object> GetEnumerator() => ((IEnumerable<object>)values).GetEnumerator();
            public static PatternCollection Create(ReadOnlySpan<object> values) => new(values.ToArray());
        }
        """;

    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(IEntity).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    private static async Task CheckReturnedCollectionAsync(string member, bool reports)
    {
        var source = $$"""
            public sealed class Model : IEntity{{(member.Contains("IView.", StringComparison.Ordinal) ? ", IView" : "")}}
            {
                private readonly List<Id> _items = [];
                {{member}}
            }
            """;

        var diagnostics = await AnalyzeAsync(CreateCompilation(source));

        Assert.True(reports == diagnostics.Any(diagnostic => diagnostic.Id == "PDOMAIN005"), member);
    }

    private static CSharpCompilation CreateWithoutDomainLibrary(string source)
    {
        return CSharpCompilation.Create("IsolatedModel", [CSharpSyntaxTree.ParseText(source, path: "IsolatedModel.cs")],
            References.Where(reference => reference.Display != typeof(IEntity).Assembly.Location),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static CSharpCompilation CreateCompilation(string source, string assemblyName = "DomainStateAnalyzerTests")
    {
        var tree = CSharpSyntaxTree.ParseText(StateTypes + Environment.NewLine + source, path: "Model.cs");
        return CSharpCompilation.Create(assemblyName, [tree], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(CSharpCompilation compilation, AnalyzerOptions? options = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.DoesNotContain(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
        Assert.All(diagnostics, diagnostic => Assert.Equal("PDomain", diagnostic.Descriptor.Category));
        return diagnostics;
    }
}
