using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

using PANiXiDA.Core.Domain.Analyzers.State;
using PANiXiDA.Core.Domain.CodeFixes.Collections;
using PANiXiDA.Core.Domain.Entities;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Collections;

public sealed class CollectionExposureCodeFixTests
{
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(IEntity).Assembly.Location)
            .Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    [Theory(DisplayName = "A direct list return can be replaced with a read-only view")]
    [InlineData("public IReadOnlyList<ItemId> Items => _items;", "=> _items.AsReadOnly();")]
    [InlineData("public IReadOnlyCollection<ItemId> Get() { return this._items; }", "return this._items.AsReadOnly();")]
    [InlineData("public IReadOnlyList<ItemId> Items { get => (_items); }", "get => (_items).AsReadOnly();")]
    [InlineData("public IEnumerable<ItemId> Get(List<ItemId> items) => items;", "=> items.AsReadOnly();")]
    [InlineData("public IReadOnlyList<ItemId> Get(List<ItemId>? items) { ArgumentNullException.ThrowIfNull(items); return items; }",
        "return items.AsReadOnly();")]
    [InlineData("public IEnumerable Get() { var items = _items; return /* before */ items /* after */; }",
        "return /* before */ items.AsReadOnly() /* after */;")]
    [InlineData("public IEnumerable<object> Get(List<string> items) => items;", "=> items.AsReadOnly();")]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { 1, _items.AsReadOnly() }; return values; }", "return values.AsReadOnly();")]
    [InlineData("public IReadOnlyCollection<object> Get() { List<object> values = [1, _items.AsReadOnly()]; return values; }", "return values.AsReadOnly();")]
    public async Task CodeFix_Should_WrapList_When_ReturnTypeIsCompatible(string member, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var project = CreateProject(workspace, "Models");
        var document = AddModel(project, "Model", member);
        var provider = new CollectionExposureCodeFixProvider();
        var cancellationToken = TestContext.Current.CancellationToken;

        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, cancellationToken));
        var action = Assert.Single(await GetActionsAsync(provider, document, diagnostic, cancellationToken));
        var fixedSolution = await ApplyAsync(action, cancellationToken);

        var fixedDocument = fixedSolution.GetDocument(document.Id)!;
        Assert.Contains(expected, (await fixedDocument.GetTextAsync(cancellationToken)).ToString());
        Assert.Empty(await AnalyzeAsync(fixedDocument.Project, cancellationToken));
    }

    [Theory(DisplayName = "A fix is withheld when wrapping cannot safely satisfy the return contract")]
    [InlineData("public IReadOnlyList<ItemId>? Get(List<ItemId>? items) => items;")]
    [InlineData("public IReadOnlyList<ItemId> Get(List<ItemId>? items) => items!;")]
    [InlineData("public IReadOnlyList<ItemId> Get() {\n#nullable disable\nreturn _items;\n#nullable restore\n}")]
    [InlineData("public IReadOnlyList<ItemId>? Get(List<ItemId> items) { if (items is null) return items; return _items.AsReadOnly(); }")]
    [InlineData("#nullable disable\nprivate readonly List<ItemId> _oblivious;\n#nullable restore\npublic IReadOnlyList<ItemId> Get() => _oblivious;")]
    [InlineData("public List<ItemId> Items => _items;")]
    [InlineData("public IList<ItemId> Items => _items;")]
    [InlineData("public object Items => _items;")]
    [InlineData("public IReadOnlyList<ItemId> Items => (IReadOnlyList<ItemId>)_items;")]
    [InlineData("public IReadOnlyList<List<ItemId>> Get(List<List<ItemId>> items) => items;")]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { _items }; return values; }")]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object> { _items }; var alias = values; return alias; }")]
    [InlineData("public IReadOnlyCollection<object> Get() { var values = new List<object>(); values.Add(_items); return values; }")]
    [InlineData("public IReadOnlyCollection<object> Get(List<object> values) => values;")]
    [InlineData("private readonly List<object> _values = [new List<ItemId>()]; public IReadOnlyCollection<object> Get() => _values;")]
    [InlineData("public IReadOnlyList<ItemId> Get(DerivedList items) => items; public sealed class DerivedList : List<ItemId>;")]
    [InlineData("public IReadOnlyList<ItemId> Get(bool flag) => flag ? _items : new List<ItemId>();")]
    [InlineData("public IEnumerable<IReadOnlyList<ItemId>> Get() { yield return _items; }")]
    [InlineData("public IReadOnlyList<ItemId> Get() => Create(); private List<ItemId> Create() => _items;")]
    [InlineData("public IReadOnlyList<ItemId> Items { get; private set; } = new List<ItemId>();")]
    public async Task CodeFix_Should_SkipList_When_ReplacementIsUnsafe(string member)
    {
        using var workspace = new AdhocWorkspace();
        var project = CreateProject(workspace, "Models");
        var document = AddModel(project, "Model", member);
        var provider = new CollectionExposureCodeFixProvider();
        var cancellationToken = TestContext.Current.CancellationToken;

        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, cancellationToken));
        var actions = await GetActionsAsync(provider, document, diagnostic, cancellationToken);

        Assert.Empty(actions);
    }

    [Theory(DisplayName = "A stale code fix marker cannot produce an incompatible edit")]
    [InlineData("public List<ItemId> Get() => _items;", true)]
    [InlineData("public IComparable Get() { return 1; }", true)]
    [InlineData("public IReadOnlyList<ItemId> Get() => Array.Empty<ItemId>();", true)]
    [InlineData("public IReadOnlyList<ItemId> Get() => new List<ItemId>();", true)]
    [InlineData("public IReadOnlyList<ItemId> Get() => missing;", true)]
    [InlineData("public IReadOnlyList<ItemId> Get() => new CustomList(); public sealed class CustomList : List<ItemId> { public new string AsReadOnly() => string.Empty; }", true)]
    [InlineData("public ISet<ItemId> Get() => new CustomSet(); public sealed class CustomSet : HashSet<ItemId> { public System.Collections.ObjectModel.ReadOnlyCollection<ItemId> AsReadOnly() => new List<ItemId>().AsReadOnly(); }", true)]
    [InlineData("public IReadOnlyList<ItemId> Get() => _items;", false)]
    public async Task CodeFix_Should_SkipStaleDiagnostic_When_ReplacementCannotBeVerified(string member, bool reportOnExpression)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddModel(CreateProject(workspace, "Models"), "Model", member);
        var cancellationToken = TestContext.Current.CancellationToken;
        var root = (await document.GetSyntaxRootAsync(cancellationToken))!;
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().First(node => node.Identifier.ValueText == "Get");
        var expression = method.ExpressionBody?.Expression ?? method.Body!.Statements.OfType<ReturnStatementSyntax>().Single().Expression!;
        var location = reportOnExpression ? expression.GetLocation() : method.GetLocation();
        var descriptor = new DomainStateAnalyzer().SupportedDiagnostics.Single(rule => rule.Id == "PDOMAIN005");
        var properties = ImmutableDictionary<string, string?>.Empty.Add(nameof(List<>.AsReadOnly), null);
        var diagnostic = Diagnostic.Create(descriptor, location, properties, "Get");

        var actions = await GetActionsAsync(new CollectionExposureCodeFixProvider(), document, diagnostic, cancellationToken);

        Assert.Empty(actions);
    }

    [Fact(DisplayName = "Fix All replaces eligible returns in multiple documents and projects")]
    public async Task FixAll_Should_WrapEligibleLists_When_ScopeIsSolution()
    {
        using var workspace = new AdhocWorkspace();
        const string member = """
            public IReadOnlyList<ItemId> Items => _items;
            public IReadOnlyCollection<ItemId> Get() { return _items; }
            public object Raw => _items;
            """;
        var first = AddModel(CreateProject(workspace, "First"), "FirstModel", member);
        var second = AddModel(first.Project, "SecondModel", member);
        Assert.True(workspace.TryApplyChanges(second.Project.Solution));
        var third = AddModel(CreateProject(workspace, "Second"), "ThirdModel", member);
        var unsafeDocument = AddModel(third.Project, "UnsafeModel", "public object Raw => _items;");
        var solution = unsafeDocument.Project.Solution;
        var document = solution.GetDocument(first.Id)!;
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = new CollectionExposureCodeFixProvider();
        var diagnostics = new SolutionDiagnostics();
        var firstDiagnostic = (await diagnostics.GetDocumentDiagnosticsAsync(document, cancellationToken)).First();
        var single = Assert.Single(await GetActionsAsync(provider, document, firstDiagnostic, cancellationToken));
        var context = new FixAllContext(document, provider, FixAllScope.Solution, single.EquivalenceKey,
            provider.FixableDiagnosticIds, diagnostics, cancellationToken);

        var fixAll = provider.GetFixAllProvider();
        Assert.Contains(FixAllScope.Solution, fixAll.GetSupportedFixAllScopes());
        var action = await fixAll.GetFixAsync(context);
        Assert.NotNull(action);
        var fixedSolution = await ApplyAsync(action, cancellationToken);

        foreach (var documentId in new[] { first.Id, second.Id, third.Id })
        {
            var fixedDocument = fixedSolution.GetDocument(documentId)!;
            var text = (await fixedDocument.GetTextAsync(cancellationToken)).ToString();
            Assert.Contains("Items => _items.AsReadOnly();", text);
            Assert.Contains("return _items.AsReadOnly();", text);
            Assert.Contains("Raw => _items;", text);
            Assert.Single(await diagnostics.GetDocumentDiagnosticsAsync(fixedDocument, cancellationToken));
        }

        var unchanged = fixedSolution.GetDocument(unsafeDocument.Id)!;
        Assert.Equal((await unsafeDocument.GetTextAsync(cancellationToken)).ToString(),
            (await unchanged.GetTextAsync(cancellationToken)).ToString());
    }

    [Fact(DisplayName = "A collection exposed by an entity's source base can be wrapped in its declaration")]
    public async Task CodeFix_Should_WrapList_When_ReturnIsDeclaredOnSourceBase()
    {
        using var workspace = new AdhocWorkspace();
        var project = CreateProject(workspace, "Models");
        var document = project.AddDocument("Model.cs", """
            using System.Collections.Generic;
            using PANiXiDA.Core.Domain.Entities;

            public abstract class Base
            {
                private readonly List<int> _items = [];
                public IReadOnlyList<int> Items => _items;
            }

            public sealed class Model : Base, IEntity;
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = new CollectionExposureCodeFixProvider();

        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, cancellationToken));
        var action = Assert.Single(await GetActionsAsync(provider, document, diagnostic, cancellationToken));
        var fixedSolution = await ApplyAsync(action, cancellationToken);

        var fixedDocument = fixedSolution.GetDocument(document.Id)!;
        Assert.Contains("Items => _items.AsReadOnly();", (await fixedDocument.GetTextAsync(cancellationToken)).ToString());
        Assert.Empty(await AnalyzeAsync(fixedDocument.Project, cancellationToken));
    }

    private static Project CreateProject(AdhocWorkspace workspace, string name)
    {
        return workspace.AddProject(name, LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable))
            .WithMetadataReferences(References);
    }

    private static Document AddModel(Project project, string name, string member)
    {
        var text = $$"""
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using PANiXiDA.Core.Domain.Entities;
            using PANiXiDA.Core.Domain.Identifiers;

            namespace {{name}};

            public readonly record struct ItemId(Guid Value) : IStronglyTypedId;
            public sealed class Model : IEntity
            {
                private readonly List<ItemId> _items = [];
                {{member}}
            }
            """;
        return project.AddDocument(name + ".cs", SourceText.From(text));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(Project project, CancellationToken cancellationToken)
    {
        var compilation = (await project.GetCompilationAsync(cancellationToken))!;
        Assert.DoesNotContain(compilation.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var diagnostics = await compilation.WithAnalyzers([new DomainStateAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
        return [.. diagnostics.Where(diagnostic => diagnostic.Id == "PDOMAIN005")
            .OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)];
    }

    private static async Task<List<CodeAction>> GetActionsAsync(
        CollectionExposureCodeFixProvider provider, Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
    {
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), cancellationToken);
        await provider.RegisterCodeFixesAsync(context);
        return actions;
    }

    private static async Task<Solution> ApplyAsync(CodeAction action, CancellationToken cancellationToken)
    {
        var operations = await action.GetOperationsAsync(cancellationToken);
        return Assert.Single(operations.OfType<ApplyChangesOperation>()).ChangedSolution;
    }

    private sealed class SolutionDiagnostics : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document, CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken);
            var diagnostics = await AnalyzeAsync(document.Project, cancellationToken);
            return diagnostics.Where(diagnostic => diagnostic.Location.SourceTree == tree);
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project, CancellationToken cancellationToken)
        {
            return Task.FromResult<IEnumerable<Diagnostic>>([]);
        }

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project, CancellationToken cancellationToken)
        {
            return await AnalyzeAsync(project, cancellationToken);
        }
    }
}
