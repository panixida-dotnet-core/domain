using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

using PANiXiDA.Core.Domain.CodeFixes;
using PANiXiDA.Core.Domain.Entities;
using PANiXiDA.Core.Domain.Generators;
using PANiXiDA.Core.Domain.Generators.Enumerations;
using PANiXiDA.Core.Domain.Generators.Identifiers;
using PANiXiDA.Core.Domain.Generators.State;
using PANiXiDA.Core.Domain.Generators.ValueObjects;

namespace PANiXiDA.Core.Domain.UnitTests.State;

public sealed class DeclarationCodeFixTests
{
    private const string Imports = """
        using System;
        using PANiXiDA.Core.Domain.Entities;
        using PANiXiDA.Core.Domain.Enumerations;
        using PANiXiDA.Core.Domain.Identifiers;
        using PANiXiDA.Core.Domain.ValueObjects;

        """;

    private const string Status = """
        public sealed class Status(int id, string name) : Enumeration<Status>(id, name)
        {
            public static readonly Status Active = new(1, nameof(Active));
        }
        """;

    private const string Name = "public sealed class Name : ValueObject { public string Text { get; } = string.Empty; }";
    private const string Identifier = "public readonly partial record struct ItemId(Guid Value) : IStronglyTypedId;";

    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Append(typeof(IEntity).Assembly.Location).Distinct(StringComparer.Ordinal)
            .Select(path => MetadataReference.CreateFromFile(path))
    ];

    [Theory(DisplayName = "A partial declaration fix enables domain source generation")]
    [InlineData(Status, "PDOMAIN101", "sealed partial class Status")]
    [InlineData("class Holder { " + Name + " }", "PDOMAIN201", "partial class Holder { public sealed partial class Name")]
    [InlineData("public class Holder { " + Identifier + " }", "PDOMAIN301", "public partial class Holder")]
    public async Task CodeFix_Should_AddPartial_When_GeneratorRequiresIt(string source, string id, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Domain").AddDocument("Domain.cs", Imports + source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, token));
        Assert.Equal(id, diagnostic.Id);
        var compilation = (await document.Project.GetCompilationAsync(token))!;
        var generatorDiagnostic = Assert.Single(CreateGeneratorDriver().RunGenerators(compilation, token).GetRunResult().Diagnostics);
        Assert.Equal(diagnostic, generatorDiagnostic);

        var provider = new PartialDeclarationCodeFixProvider();
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic.Location.SourceSpan, [diagnostic, generatorDiagnostic],
            (action, _) => actions.Add(action), token);
        await provider.RegisterCodeFixesAsync(context);
        var action = Assert.Single(actions);
        var fixedDocument = (await ApplyAsync(action, token)).GetDocument(document.Id)!;

        Assert.Contains(expected, (await fixedDocument.GetTextAsync(token)).ToString());
        await AssertGeneratesAsync(fixedDocument.Project, token);
    }

    [Fact(DisplayName = "A partial declaration fix updates containing type parts in other documents")]
    public async Task CodeFix_Should_AddPartialAcrossDocuments_When_ContainingTypeHasParts()
    {
        using var workspace = new AdhocWorkspace();
        var first = CreateProject(workspace, "Domain").AddDocument("First.cs", Imports + "public partial class Holder { " + Status + " }");
        var second = first.Project.AddDocument("Second.cs", "public class Holder { }");
        first = second.Project.GetDocument(first.Id)!;
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await AnalyzeAsync(first.Project, token));

        var action = Assert.Single(await GetActionsAsync(new PartialDeclarationCodeFixProvider(), first, diagnostic, token));
        var solution = await ApplyAsync(action, token);

        Assert.Contains("sealed partial class Status", (await solution.GetDocument(first.Id)!.GetTextAsync(token)).ToString());
        Assert.Equal("public partial class Holder { }", (await solution.GetDocument(second.Id)!.GetTextAsync(token)).ToString());
        await AssertGeneratesAsync(solution.GetProject(first.Project.Id)!, token);
    }

    [Theory(DisplayName = "A partial declaration fix respects file-local and unrelated declarations")]
    [InlineData("file class Holder { " + Status + " }")]
    [InlineData("class Holder { " + Status + " } class Holder { }")]
    public async Task CodeFix_Should_SkipPartial_When_DeclarationCannotBeSafelyExtended(string source)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Domain").AddDocument("Domain.cs", Imports + source);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, token));

        Assert.Empty(await GetActionsAsync(new PartialDeclarationCodeFixProvider(), document, diagnostic, token));
    }

    [Fact(DisplayName = "A partial declaration fix cannot edit generated containing type declarations")]
    public async Task CodeFix_Should_SkipPartial_When_ContainingTypePartIsGenerated()
    {
        using var workspace = new AdhocWorkspace();
        var project = CreateProject(workspace, "Domain").AddAnalyzerReference(new GeneratedPartReference());
        var document = project.AddDocument("Domain.cs", Imports + "public partial class Holder { " + Status + " }");
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, token));

        Assert.Empty(await GetActionsAsync(new PartialDeclarationCodeFixProvider(), document, diagnostic, token));
    }

    [Theory(DisplayName = "Stale diagnostics cannot add modifiers to unrelated syntax")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CodeFix_Should_SkipPartial_When_DiagnosticDoesNotIdentifyDeclaration(bool onMember)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Domain").AddDocument("Domain.cs", Imports + Status);
        var token = TestContext.Current.CancellationToken;
        var root = (await document.GetSyntaxRootAsync(token))!;
        var declaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
        var location = onMember ? declaration.Members[0].GetFirstToken().GetLocation() : declaration.Keyword.GetLocation();
        var diagnostic = Diagnostic.Create(new PartialDeclarationAnalyzer().SupportedDiagnostics[0], location, "Status");

        Assert.Empty(await GetActionsAsync(new PartialDeclarationCodeFixProvider(), document, diagnostic, token));
    }

    [Fact(DisplayName = "Partial diagnostics respect the existing identifier generation opt-in")]
    public async Task Analyze_Should_IgnoreDeclarations_When_IdentifierGenerationDoesNotApply()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateProject(workspace, "Domain").AddDocument("Domain.cs", Imports + """
            public class Unrelated;
            public struct Plain;
            public partial struct Other : IDisposable { public void Dispose() { } }
            public readonly record struct OptIn(Guid Value) : IStronglyTypedId;
            """);

        Assert.Empty(await AnalyzeAsync(document.Project, TestContext.Current.CancellationToken));
    }

    [Theory(DisplayName = "Fix All makes nested declarations partial in the selected scope")]
    [InlineData(FixAllScope.Document)]
    [InlineData(FixAllScope.Project)]
    [InlineData(FixAllScope.Solution)]
    public async Task FixAll_Should_AddPartial_When_SeveralRulesShareContainingTypes(FixAllScope scope)
    {
        using var workspace = new AdhocWorkspace();
        var first = CreateProject(workspace, "First").AddDocument("First.cs",
            Imports + "public class Holder { " + Status + "\n" + Name + "\n" + Identifier + " }");
        var sibling = first.Project.AddDocument("Sibling.cs", Imports + Name);
        Assert.True(workspace.TryApplyChanges(sibling.Project.Solution));
        var second = CreateProject(workspace, "Second").AddDocument("Second.cs", Imports + Name);
        var token = TestContext.Current.CancellationToken;
        var document = second.Project.Solution.GetDocument(first.Id)!;

        var solution = await FixAllAsync(new PartialDeclarationCodeFixProvider(), document, token, scope);

        var firstProject = solution.GetProject(first.Project.Id)!;
        if (scope == FixAllScope.Document)
        {
            var remaining = Assert.Single(await AnalyzeAsync(firstProject, token));
            Assert.Equal("Sibling.cs", remaining.Location.SourceTree!.FilePath);
        }
        else
        {
            await AssertGeneratesAsync(firstProject, token);
        }

        var secondProject = solution.GetProject(second.Project.Id)!;
        if (scope == FixAllScope.Solution)
        {
            await AssertGeneratesAsync(secondProject, token);
        }
        else
        {
            Assert.Single(await AnalyzeAsync(secondProject, token));
        }
    }

    [Theory(DisplayName = "The private setter preserves the public getter and its initialization")]
    [InlineData("public ItemId Id { get; private init; }")]
    [InlineData("public ItemId Id { get; private /* access */ init; } = new(Guid.Empty);")]
    public async Task CodeFix_Should_UsePrivateSetter_When_AutoPropertyInitIsPrivate(string member)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddEntity(CreateProject(workspace, "Domain"), "Model", member);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, token));

        var action = Assert.Single(await GetActionsAsync(new PrivateSetterCodeFixProvider(), document, diagnostic, token));
        var fixedDocument = (await ApplyAsync(action, token)).GetDocument(document.Id)!;

        Assert.Contains(member.Replace("init;", "set;", StringComparison.Ordinal), (await fixedDocument.GetTextAsync(token)).ToString());
        await AssertGeneratesAsync(fixedDocument.Project, token);
    }

    [Theory(DisplayName = "The private setter fix is withheld when it would change an accessible contract or custom logic")]
    [InlineData("public ItemId Id { get; init; }")]
    [InlineData("public ItemId Id { get; set; }")]
    [InlineData("public ItemId Id { get; }")]
    [InlineData("public ItemId Id;")]
    [InlineData("public virtual ItemId Id { get; private init; }")]
    [InlineData("private readonly ItemId _id; public ItemId Id { get => _id; private init => _id = value; }")]
    [InlineData("private readonly ItemId _id; public ItemId Id { get { return _id; } private init { _id = value; } }")]
    public async Task CodeFix_Should_SkipPrivateSetter_When_AccessorIsNotAnOrdinaryPrivateInit(string member)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddEntity(CreateProject(workspace, "Domain"), "Model", member);
        var token = TestContext.Current.CancellationToken;
        var diagnostic = Assert.Single(await AnalyzeAsync(document.Project, token));

        Assert.Empty(await GetActionsAsync(new PrivateSetterCodeFixProvider(), document, diagnostic, token));
    }

    [Fact(DisplayName = "Fix All skips public initializers while converting private ones across projects")]
    public async Task FixAll_Should_UsePrivateSetters_When_ScopeIsSolution()
    {
        using var workspace = new AdhocWorkspace();
        var first = AddEntity(CreateProject(workspace, "First"), "First", "public ItemId Id { get; private init; }");
        Assert.True(workspace.TryApplyChanges(first.Project.Solution));
        var second = AddEntity(CreateProject(workspace, "Second"), "Second",
            "public ItemId Id { get; private init; } public ItemId Public { get; init; }");
        var token = TestContext.Current.CancellationToken;

        var solution = await FixAllAsync(new PrivateSetterCodeFixProvider(), second, token);

        Assert.Empty(await AnalyzeAsync(solution.GetProject(first.Project.Id)!, token));
        var fixedSecond = solution.GetDocument(second.Id)!;
        Assert.Single(await AnalyzeAsync(fixedSecond.Project, token));
        var text = (await fixedSecond.GetTextAsync(token)).ToString();
        Assert.Contains("Id { get; private set; }", text);
        Assert.Contains("Public { get; init; }", text);
    }

    private static Project CreateProject(AdhocWorkspace workspace, string name)
    {
        return workspace.AddProject(name, LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable))
            .WithMetadataReferences(References);
    }

    private static Document AddEntity(Project project, string name, string member)
    {
        return project.AddDocument(name + ".cs", Imports + Identifier + $"\npublic class {name} : IEntity {{ {member} }}");
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(Project project, CancellationToken cancellationToken)
    {
        var compilation = (await project.GetCompilationAsync(cancellationToken))!;
        var diagnostics = await compilation.WithAnalyzers([new PartialDeclarationAnalyzer(), new DomainStateAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "AD0001");
        return diagnostics;
    }

    private static async Task AssertGeneratesAsync(Project project, CancellationToken cancellationToken)
    {
        Assert.Empty(await AnalyzeAsync(project, cancellationToken));
        var compilation = (await project.GetCompilationAsync(cancellationToken))!;
        CreateGeneratorDriver()
            .RunGeneratorsAndUpdateCompilation(compilation, out var generated, out var diagnostics, cancellationToken);
        Assert.Empty(diagnostics);
        Assert.DoesNotContain(generated.GetDiagnostics(cancellationToken), diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    private static CSharpGeneratorDriver CreateGeneratorDriver()
    {
        return CSharpGeneratorDriver.Create(new EnumerationGenerator().AsSourceGenerator(),
            new ValueObjectGenerator().AsSourceGenerator(), new StronglyTypedIdGenerator().AsSourceGenerator());
    }

    private static async Task<List<CodeAction>> GetActionsAsync(CodeFixProvider provider, Document document, Diagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        var actions = new List<CodeAction>();
        await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), cancellationToken));
        return actions;
    }

    private static async Task<Solution> ApplyAsync(CodeAction action, CancellationToken cancellationToken)
    {
        return Assert.Single((await action.GetOperationsAsync(cancellationToken)).OfType<ApplyChangesOperation>()).ChangedSolution;
    }

    private static async Task<Solution> FixAllAsync(CodeFixProvider provider, Document document, CancellationToken cancellationToken,
        FixAllScope scope = FixAllScope.Solution)
    {
        var tree = await document.GetSyntaxTreeAsync(cancellationToken);
        var diagnostic = (await AnalyzeAsync(document.Project, cancellationToken)).OrderBy(item => item.Location.SourceSpan.Start)
            .First(item => provider.FixableDiagnosticIds.Contains(item.Id) && item.Location.SourceTree == tree);
        var single = Assert.Single(await GetActionsAsync(provider, document, diagnostic, cancellationToken));
        var context = new FixAllContext(document, provider, scope, single.EquivalenceKey,
            provider.FixableDiagnosticIds, new SolutionDiagnostics(), cancellationToken);
        var fixAll = provider.GetFixAllProvider()!;
        Assert.Contains(scope, fixAll.GetSupportedFixAllScopes());
        var action = await fixAll.GetFixAsync(context);
        Assert.NotNull(action);
        return await ApplyAsync(action, cancellationToken);
    }

    private sealed class SolutionDiagnostics : FixAllContext.DiagnosticProvider
    {
        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken);
            return (await AnalyzeAsync(document.Project, cancellationToken)).Where(diagnostic => diagnostic.Location.SourceTree == tree);
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>([]);

        public override async Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken)
        {
            return [.. await AnalyzeAsync(project, cancellationToken),
                Diagnostic.Create(new PartialDeclarationAnalyzer().SupportedDiagnostics[0], Location.None, "Unknown")];
        }
    }

    private sealed class GeneratedPartReference : AnalyzerReference
    {
        public override string? FullPath => null;

        public override object Id => this;

        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzers(string language) => [];

        public override ImmutableArray<DiagnosticAnalyzer> GetAnalyzersForAllLanguages() => [];

        public override ImmutableArray<ISourceGenerator> GetGenerators(string language) => [new GeneratedPart().AsSourceGenerator()];
    }

    private sealed class GeneratedPart : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterPostInitializationOutput(output => output.AddSource("Holder.g.cs", "public class Holder { }"));
        }
    }
}
