using Microsoft.CodeAnalysis;

using PANiXiDA.Core.Domain.CodeFixes.State;

namespace PANiXiDA.Core.Domain.CodeFixes.UnitTests.Declarations;

public sealed partial class DeclarationCodeFixTests
{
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
}
