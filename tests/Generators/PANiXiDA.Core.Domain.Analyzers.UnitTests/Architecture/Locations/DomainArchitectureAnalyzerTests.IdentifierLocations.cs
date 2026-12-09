using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string PersonOwner = """
        namespace Sample.Domain.People;
        using Sample.Identifiers;
        public abstract class Parent<T>(T id) : AggregateRoot<T>(id) where T : struct, IStronglyTypedId;
        public sealed class Person(IDENTIFIER id) : Parent<IDENTIFIER>(id);
        """;

    [Fact(DisplayName = "An inherited owner ID is valid in its own file next to the owner")]
    public async Task IdentifierLocation_Should_AcceptLocalId_When_TheOwnerInheritsTheContract()
    {
        const string owner = """
            namespace Sample.Domain.People;
            public abstract class Parent<T>(T id) : Entity<T>(id) where T : struct, IStronglyTypedId;
            public sealed class Person(PersonId id) : Parent<PersonId>(id);
            """;
        const string identifier = """
            namespace Sample.Domain.People;
            public readonly record struct PersonId(Guid Value) : IStronglyTypedId;
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(owner, "People/Person.cs"), identifier, "People/PersonId.cs");

        Assert.Empty(await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule));
    }

    [Theory(DisplayName = "Owner ID name, namespace and physical path are checked independently")]
    [InlineData("OtherId", "Sample.Domain.People", "People/OtherId.cs", "must be named 'PersonId'")]
    [InlineData("PersonId", "Sample.Identifiers", "People/PersonId.cs", "namespace 'Sample.Domain.People'")]
    [InlineData("PersonId", "Sample.Domain.People", "PersonId.cs", "People/PersonId.cs")]
    public async Task IdentifierLocation_Should_ReportIndividualViolation_When_TheLocalIdIsInvalid(
        string identifierName, string identifierNamespace, string path, string message)
    {
        var identifier = $$"""
            namespace {{identifierNamespace}};
            public readonly record struct {{identifierName}}(Guid Value) : IStronglyTypedId;
            """;
        var owner = PersonOwner.Replace("IDENTIFIER", identifierName, StringComparison.Ordinal)
            .Replace("Sample.Identifiers", identifierNamespace, StringComparison.Ordinal);
        var compilation = AddLocationSource(CreateLocationCompilation(owner, "People/Person.cs"), identifier, path);

        AssertLocation(await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule), IdentifierLocationRule, message);
    }

    [Fact(DisplayName = "An entity contract without the generic base does not declare an owner ID")]
    public async Task IdentifierLocation_Should_ReportMissingId_When_TheEntityOnlyImplementsTheMarker()
    {
        const string owner = "namespace Sample.Domain.People; public sealed class Person : IEntity;";
        var compilation = CreateLocationCompilation(owner, "People/Person.cs");

        AssertLocation(await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule),
            IdentifierLocationRule, "must have an identifier defined by Entity<TId>");
    }

    [Fact(DisplayName = "The owner ID must implement the identifier contract")]
    public async Task IdentifierLocation_Should_ReportMissingContract_When_TheIdIsNotStronglyTyped()
    {
        const string identifier = "namespace Sample.Domain.People; public readonly record struct PersonId;";
        var owner = PersonOwner.Replace("IDENTIFIER", "PersonId", StringComparison.Ordinal)
            .Replace("Sample.Identifiers", "Sample.Domain.People", StringComparison.Ordinal);
        var compilation = AddLocationSource(CreateLocationCompilation(owner, "People/Person.cs"), identifier, "People/PersonId.cs");

        var diagnostics = await AnalyzeAsync(compilation, checkCompilation: false, options: new AnalyzerOptions([], new LocationOptionsProvider()));

        AssertLocation([.. diagnostics.Where(diagnostic => diagnostic.Id == IdentifierLocationRule)],
            IdentifierLocationRule, "must implement IStronglyTypedId");
    }

    [Fact(DisplayName = "An ID declared in metadata cannot satisfy the local owner file convention")]
    public async Task IdentifierLocation_Should_ReportOnTheOwner_When_TheIdIsNotDeclaredLocally()
    {
        const string identifier = "namespace Sample.Domain.People; public readonly record struct PersonId(Guid Value) : IStronglyTypedId;";
        var owner = PersonOwner.Replace("IDENTIFIER", "PersonId", StringComparison.Ordinal)
            .Replace("Sample.Identifiers", "Sample.Domain.People", StringComparison.Ordinal);
        var compilation = CreateLocationCompilation(owner, "People/Person.cs").AddReferences(EmitReference(Imports + "\n" + identifier));

        var diagnostics = await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule);

        AssertLocation(diagnostics, IdentifierLocationRule, "People/PersonId.cs");
        Assert.EndsWith("People/Person.cs", diagnostics[0].Location.SourceTree!.FilePath, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Owner IDs require a namespace under the project")]
    public async Task IdentifierLocation_Should_ReportUnresolvableFolder_When_TheOwnerNamespaceIsForeign()
    {
        const string owner = "namespace Foreign.People; public sealed class Person(PersonId id) : Entity<PersonId>(id);";
        const string identifier = "namespace Foreign.People; public readonly record struct PersonId(Guid Value) : IStronglyTypedId;";
        var compilation = AddLocationSource(CreateLocationCompilation(owner, "People/Person.cs"), identifier, "People/PersonId.cs");

        AssertLocation(await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule), IdentifierLocationRule, "under 'Sample.Domain.'");
    }

    [Theory(DisplayName = "A FileManager user ID can be used by public properties or exact method parameter types")]
    [InlineData("public UserId? UserId { get; }", true)]
    [InlineData("public static UserId? UserId { get; }", true)]
    [InlineData("public void Assign(UserId id) { }", true)]
    [InlineData("public void Assign(UserId? id) { }", false)]
    [InlineData("public void Assign(in UserId id) { }", false)]
    [InlineData("private void Assign(UserId id) { }", false)]
    [InlineData("private UserId? UserId { get; }", false)]
    [InlineData("public Folder(FolderId id, UserId userId) : this(id) { }", false)]
    [InlineData("private UserId field; public ref UserId User => ref field;", false)]
    [InlineData("", false)]
    public async Task IdentifierLocation_Should_RequireAnEligibleUse_When_FileManagerDeclaresAnExternalId(string member, bool used)
    {
        var owner = $$"""
            namespace FileManager.Domain.Folders;
            using FileManager.Domain.Users;
            public sealed class Folder(FolderId id) : AggregateRoot<FolderId>(id)
            {
                {{member}}
            }
            """;
        const string localId = """
            namespace FileManager.Domain.Folders;
            public readonly record struct FolderId(Guid Value) : IStronglyTypedId;
            """;
        const string externalId = """
            namespace FileManager.Domain.Users;
            public readonly record struct UserId(Guid Value) : IStronglyTypedId;
            """;

        var compilation = CreateLocationCompilation(owner, "Folders/Folder.cs").WithAssemblyName("FileManager.Domain");
        compilation = AddLocationSource(compilation, localId, "Folders/FolderId.cs");
        compilation = AddLocationSource(compilation, externalId, "Users/UserId.cs");
        var diagnostics = await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule);

        if (used)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            AssertLocation(diagnostics, IdentifierLocationRule, "must be used by a public property or method parameter");
        }
    }

    [Theory(DisplayName = "External ID usage includes inherited public instance members but excludes inherited static members")]
    [InlineData("public UserId? UserId { get; }", true)]
    [InlineData("public static UserId? UserId { get; }", false)]
    public async Task IdentifierLocation_Should_FollowInheritedUses_When_AnEntityUsesTheIdentifier(string member, bool used)
    {
        var owner = $$"""
            namespace Sample.Domain.People;
            using Sample.Domain.Users;
            public abstract class Parent(PersonId id) : Entity<PersonId>(id)
            {
                {{member}}
            }
            public sealed class Person(PersonId id) : Parent(id);
            """;
        const string localId = "namespace Sample.Domain.People; public readonly record struct PersonId(Guid Value) : IStronglyTypedId;";
        const string externalId = "namespace Sample.Domain.Users; public readonly record struct UserId(Guid Value) : IStronglyTypedId;";
        var compilation = CreateLocationCompilation(owner, "People/Person.cs");
        compilation = AddLocationSource(compilation, localId, "People/PersonId.cs");
        compilation = AddLocationSource(compilation, externalId, "Users/UserId.cs");

        Assert.Equal(used, (await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule)).IsEmpty);
    }

    [Theory(DisplayName = "External identifiers use an owner-based name and the irregular plural folder")]
    [InlineData("PersonCode", "People", "People/PersonCode.cs", "end in 'Id'")]
    [InlineData("Id", "People", "People/Id.cs", "end in 'Id'")]
    [InlineData("PersonId", "Persons", "People/PersonId.cs", "namespace 'Sample.Domain.People'")]
    [InlineData("PersonId", "People", "Persons/PersonId.cs", "People/PersonId.cs")]
    public async Task IdentifierLocation_Should_ReportNameAndLocation_When_TheExternalIdIsMisplaced(
        string identifierName, string identifierDirectory, string path, string message)
    {
        var owner = $$"""
            namespace Sample.Domain.Folders;
            using Sample.Domain.{{identifierDirectory}};
            public sealed class Folder(FolderId id) : AggregateRoot<FolderId>(id)
            {
                public {{identifierName}}? Person { get; }
            }
            """;
        const string localId = "namespace Sample.Domain.Folders; public readonly record struct FolderId(Guid Value) : IStronglyTypedId;";
        var externalId = $$"""
            namespace Sample.Domain.{{identifierDirectory}};
            public readonly record struct {{identifierName}}(Guid Value) : IStronglyTypedId;
            """;
        var compilation = CreateLocationCompilation(owner, "Folders/Folder.cs");
        compilation = AddLocationSource(compilation, localId, "Folders/FolderId.cs");
        compilation = AddLocationSource(compilation, externalId, path);

        AssertLocation(await AnalyzeNewLocationsAsync(compilation, IdentifierLocationRule), IdentifierLocationRule, message);
    }
}
