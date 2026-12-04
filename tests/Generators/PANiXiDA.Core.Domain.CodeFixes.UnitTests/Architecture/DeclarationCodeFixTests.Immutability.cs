using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.Analyzers.Architecture;
using PANiXiDA.Core.Domain.CodeFixes.Architecture;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
    private const string EventSource = """
        using PANiXiDA.Core.Domain.DomainEvents;

        public sealed record Message : DomainEvent
        {
            private int _count;
            public Message(int value) => _count = value;
            public int Count => _count;
        }
        """;

    private const string ValueSource = """
        using System.Collections.Generic;
        using PANiXiDA.Core.Domain.ValueObjects;

        public sealed class Name : ValueObject
        {
            public int Value { get; private init; }
            public Name(int value) => Value = value;
            protected override IEnumerable<object?> GetEqualityComponents() => [Value];
        }
        """;

    [Theory(DisplayName = "Immutability fixes preserve constructor assignments")]
    [InlineData(true, "private readonly int _count;")]
    [InlineData(false, "public int Value { get; }")]
    public async Task ImmutabilityFix_Should_PreserveConstructorAssignments_When_RestrictingWrites(bool field, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", field ? EventSource : ValueSource);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token));
        var provider = GetImmutabilityProvider(field);

        var action = Assert.Single(await GetActionsAsync(provider, document, diagnostic, token));
        var changed = (await ApplyAsync(action, token)).GetDocument(document.Id)!;

        Assert.Contains(expected, (await changed.GetTextAsync(token)).ToString(), StringComparison.Ordinal);
        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(changed.Project, token));
    }

    [Theory(DisplayName = "Immutability code fixes skip fields whose change would be unsafe")]
    [InlineData("private int _count;", "public void Reset() => _count = 0;")]
    [InlineData("private int _count;", "public void Reset() => ((dynamic)this)._count = 0;")]
    [InlineData("private volatile int _count;", "")]
    [InlineData("internal int _count;", "")]
    [InlineData("private int _count, _other;", "")]
    [InlineData("[System.Obsolete] private int _count;", "")]
    [InlineData("private System.ValueTuple<int, int> _count;", "")]
    [InlineData("private int _count;", "public string Print() => _count.ToString();")]
    public async Task ReadonlyFix_Should_SkipUnsupportedFields_When_AChangeCouldAffectExistingUse(string field, string member)
    {
        using var workspace = new AdhocWorkspace();
        var source = "using PANiXiDA.Core.Domain.DomainEvents; public sealed record Model : DomainEvent { " + field + member + " }";
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", source);
        var token = TestContext.Current.CancellationToken;
        var provider = new ReadonlyFieldCodeFixProvider();

        var diagnostics = await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token);

        Assert.NotEmpty(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Assert.Empty(await GetActionsAsync(provider, document, diagnostic, token));
        }
    }

    [Theory(DisplayName = "Getter fixes skip public writers, used writers, non-auto accessors, and attributed writers")]
    [InlineData("public int Value { get; init; }", "")]
    [InlineData("public int Value { get; private init; }", "public Name Copy() => new Name(0) { Value = 1 };")]
    [InlineData("public int Value { get; private set; }", "public void Set() => ((dynamic)this).Value = 1;")]
    [InlineData("public int Value { get => 0; private set { } }", "")]
    [InlineData("public int Value { get; [System.Obsolete] private init; }", "")]
    [InlineData("[System.Obsolete] public int Value { get; private init; }", "")]
    [InlineData("public partial int Value { get; private set; } public partial int Value { get; private set => field = value; }", "")]
    [InlineData("private int Value => 0;", "")]
    [InlineData("private int Value { get; }", "")]
    public async Task GetterFix_Should_SkipUnsafeAccessorChanges_When_PropertiesAreDeclared(string property, string member)
    {
        using var workspace = new AdhocWorkspace();
        var source = ValueSource.Replace("public int Value { get; private init; }", property + member, StringComparison.Ordinal)
            .Replace("public sealed class Name", "public sealed partial class Name", StringComparison.Ordinal);
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token),
            item => item.Id == "PDOMAIN013");

        Assert.Empty(await GetActionsAsync(new ImmutablePropertyCodeFixProvider(), document, diagnostic, token));
    }

    [Theory(DisplayName = "Immutability Fix All updates separate projects within a solution")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ImmutabilityFixAll_Should_UpdateBothProjects_When_ScopeIsSolution(bool field)
    {
        using var workspace = new AdhocWorkspace();
        var source = field ? EventSource : ValueSource;
        var first = CreateProject(workspace, "First").AddDocument("First.cs", source);
        Assert.True(workspace.TryApplyChanges(first.Project.Solution));
        var second = CreateProject(workspace, "Second").AddDocument("Second.cs", source);
        var token = TestContext.Current.CancellationToken;

        var solution = await FixAllAsync(GetImmutabilityProvider(field), second, token, diagnostics: new ArchitectureDiagnostics());

        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(solution.GetProject(first.Project.Id)!, token));
        Assert.Empty(await ArchitectureDiagnostics.AnalyzeProjectAsync(solution.GetProject(second.Project.Id)!, token));
    }

    [Theory(DisplayName = "Readonly fixes preserve reference and enum field access")]
    [InlineData("public string Name => this._value;", "string")]
    [InlineData("public System.DayOfWeek Day => this._value;", "System.DayOfWeek")]
    public async Task ReadonlyFix_Should_AllowPlainMemberReads_When_CompilerCanPreserveAccess(string member, string fieldType)
    {
        using var workspace = new AdhocWorkspace();
        var source = "using PANiXiDA.Core.Domain.DomainEvents; public sealed record Model : DomainEvent { private "
            + fieldType + " _value = default!; " + member + " }";
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token));

        Assert.Single(await GetActionsAsync(new ReadonlyFieldCodeFixProvider(), document, diagnostic, token));
    }

    [Theory(DisplayName = "Existing compiler errors do not hide an independent get-only property edit")]
    [InlineData(OutputKind.DynamicallyLinkedLibrary)]
    [InlineData(OutputKind.ConsoleApplication)]
    public async Task GetterFix_Should_AllowSafeEdit_When_OriginalCompilerErrorsStayUnchanged(OutputKind outputKind)
    {
        using var workspace = new AdhocWorkspace();
        var source = ValueSource.Replace("protected override IEnumerable<object?> GetEqualityComponents() => [Value];",
            "", StringComparison.Ordinal);
        var project = CreateProject(workspace, "Model").WithCompilationOptions(
            new CSharpCompilationOptions(outputKind, nullableContextOptions: NullableContextOptions.Enable));
        var document = project.AddDocument("Model.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token));

        Assert.Single(await GetActionsAsync(new ImmutablePropertyCodeFixProvider(), document, diagnostic, token));
    }

    [Fact(DisplayName = "Dynamically bound uses in an enclosing type prevent changing a private field")]
    public async Task ReadonlyFix_Should_PreservePrivateDynamicAccess_When_MemberIsInNestedType()
    {
        using var workspace = new AdhocWorkspace();
        const string source = """
            using PANiXiDA.Core.Domain.DomainEvents;

            public class Container
            {
                public void Set(dynamic model) => model._count = 1;

                public sealed record Model : DomainEvent
                {
                    private int _count;
                }
            }
            """;
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token));

        Assert.Empty(await GetActionsAsync(new ReadonlyFieldCodeFixProvider(), document, diagnostic, token));
    }

    [Fact(DisplayName = "Unknown generic value types keep their writable field access")]
    public async Task ReadonlyFix_Should_SkipUnknownValueType_When_FieldIsGeneric()
    {
        using var workspace = new AdhocWorkspace();
        const string source = """
            using PANiXiDA.Core.Domain.DomainEvents;
            public sealed record GenericEvent<T> : DomainEvent where T : struct
            {
                private T _value;
            }
            """;
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", source);
        var token = TestContext.Current.CancellationToken;
        var diagnostics = await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token);

        Assert.NotEmpty(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Assert.Empty(await GetActionsAsync(new ReadonlyFieldCodeFixProvider(), document, diagnostic, token));
        }
    }

    [Theory(DisplayName = "Getter fixes apply only at the exact property identifier span")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetterFix_Should_SkipUnrelatedDiagnosticSpans_When_ThePropertyDoesNotMatch(bool inherited)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Model").AddDocument("Model.cs", ValueSource);
        var token = TestContext.Current.CancellationToken;
        var reported = Assert.Single(await ArchitectureDiagnostics.AnalyzeProjectAsync(document.Project, token));
        var nameSpan = reported.Location.SourceSpan;
        var span = inherited
            ? new TextSpan(ValueSource.IndexOf("Name :", StringComparison.Ordinal), "Name".Length)
            : new TextSpan(nameSpan.Start, nameSpan.Length - 1);
        var diagnostic = Diagnostic.Create(reported.Descriptor, Location.Create(reported.Location.SourceTree!, span), "Name.Value");

        Assert.Empty(await GetActionsAsync(new ImmutablePropertyCodeFixProvider(), document, diagnostic, token));
    }

    private static CodeFixProvider GetImmutabilityProvider(bool field) =>
        field ? new ReadonlyFieldCodeFixProvider() : new ImmutablePropertyCodeFixProvider();

    private sealed class ArchitectureDiagnostics : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken);
            return (await AnalyzeProjectAsync(document.Project, cancellationToken)).Where(diagnostic => diagnostic.Location.SourceTree == tree);
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>([]);

        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken) =>
            AnalyzeProjectAsync(project, cancellationToken);

        internal static async Task<IEnumerable<Diagnostic>> AnalyzeProjectAsync(Project project, CancellationToken cancellationToken)
        {
            var compilation = (await project.GetCompilationAsync(cancellationToken))!;
            var diagnostics = await compilation.WithAnalyzers([new DomainArchitectureAnalyzer()])
                .GetAnalyzerDiagnosticsAsync(cancellationToken);
            Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
            return diagnostics;
        }
    }
}
