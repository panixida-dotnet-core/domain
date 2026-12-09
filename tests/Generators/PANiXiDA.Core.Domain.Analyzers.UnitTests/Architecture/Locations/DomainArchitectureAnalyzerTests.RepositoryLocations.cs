using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string RepositoryLocationRule = "PDOMAIN026";
    private const string RepositoryNameRule = "PDOMAIN027";
    private const string AggregateLocationRule = "PDOMAIN028";
    private const string IdentifierLocationRule = "PDOMAIN029";
    private const string PersonAggregate = """
        namespace Sample.Domain.People;
        public readonly record struct PersonId(Guid Value) : IStronglyTypedId;
        public sealed class Person(PersonId id) : AggregateRoot<PersonId>(id);
        """;

    [Theory(DisplayName = "Repositories require the Domain assembly even with a correct feature and path")]
    [InlineData("Sample.Domain", false)]
    [InlineData("Sample.Application", true)]
    [InlineData("Sample.Infrastructure", true)]
    public async Task RepositoryLocation_Should_RequireDomainAssembly_When_RepositoryIsDeclared(string assemblyName, bool reports)
    {
        var source = $$"""
            namespace {{assemblyName}}.People.Abstractions;
            using Sample.Domain.People;
            public interface IPeopleRepository : IRepository<PersonId, Person>;
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, "People/Abstractions/IPeopleRepository.cs")
            .WithAssemblyName(assemblyName), PersonAggregate, "People/Person.cs");

        var diagnostics = await AnalyzeNewLocationsAsync(compilation, RepositoryLocationRule, RepositoryNameRule);

        if (reports)
        {
            AssertLocation(diagnostics, RepositoryLocationRule, "must be declared in a Domain assembly");
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Theory(DisplayName = "Repository namespace and file requirements are independent")]
    [InlineData("Sample.Domain.Others.Abstractions", "Others/Abstractions/IPeopleRepository.cs", false, true)]
    [InlineData("Sample.Domain.People.Abstractions", "People/IPeopleRepository.cs", true, false)]
    [InlineData("Sample.Domain.Others.Abstractions", "People/IPeopleRepository.cs", true, true)]
    [InlineData("Sample.Domain.People.Abstractions.Internal", "People/Abstractions/Internal/IPeopleRepository.cs", false, false)]
    [InlineData("Sample.Domain.People", "People/IPeopleRepository.cs", true, true)]
    [InlineData("Other.People.Abstractions", "People/Abstractions/IPeopleRepository.cs", true, false)]
    [InlineData("Abstractions", "IPeopleRepository.cs", true, true)]
    public async Task RepositoryLocation_Should_CheckFeatureAndFileSeparately_When_RepositoryIsDeclared(
        string typeNamespace, string path, bool wrongLocation, bool wrongName)
    {
        var source = $$"""
            namespace {{typeNamespace}};
            using Sample.Domain.People;
            public interface IPeopleRepository : IRepository<PersonId, Person>;
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, path), PersonAggregate, "People/Person.cs");

        var diagnostics = await AnalyzeNewLocationsAsync(compilation, RepositoryLocationRule, RepositoryNameRule);

        Assert.Equal(wrongLocation, diagnostics.Any(diagnostic => diagnostic.Id == RepositoryLocationRule));
        Assert.Equal(wrongName, diagnostics.Any(diagnostic => diagnostic.Id == RepositoryNameRule));
    }

    [Fact(DisplayName = "The repository must be declared in the matching file")]
    public async Task RepositoryLocation_Should_ReportWrongFile_When_AnUnrelatedSourceHasTheExpectedPath()
    {
        const string repository = """
            namespace Sample.Domain.People.Abstractions;
            public interface IPeopleRepository : IRepository<PersonId, Person>;
            """;
        var compilation = CreateLocationCompilation(PersonAggregate, "People/Person.cs");
        compilation = AddLocationSource(compilation, repository, "Other.cs");
        compilation = AddLocationSource(compilation, "internal interface IUnrelated;", "People/Abstractions/IPeopleRepository.cs");

        AssertLocation(await AnalyzeNewLocationsAsync(compilation, RepositoryLocationRule, RepositoryNameRule),
            RepositoryLocationRule, "People/Abstractions/IPeopleRepository.cs");
    }

    [Fact(DisplayName = "A repository inherits its aggregate contract through a generic interface in another assembly")]
    public async Task RepositoryName_Should_ResolveInheritedContracts_When_GenericBaseIsInMetadata()
    {
        const string repository = """
            namespace Sample.Domain.People.Abstractions;
            public interface IPersonRepository : Upstream<Ignored>;
            public sealed class Ignored;
            """;
        var upstream = EmitReference(Imports + "\n" + PersonAggregate
            + "\npublic interface Upstream<T> : IRepository<PersonId, Person>;");
        var compilation = CreateLocationCompilation(repository, "People/Abstractions/IPersonRepository.cs")
            .AddReferences(upstream);

        AssertLocation(await AnalyzeNewLocationsAsync(compilation, RepositoryLocationRule, RepositoryNameRule),
            RepositoryNameRule, "'IPeopleRepository'");
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeNewLocationsAsync(CSharpCompilation compilation, params string[] rules)
    {
        var diagnostics = await AnalyzeAsync(compilation, options: new AnalyzerOptions([], new LocationOptionsProvider()));
        return [.. diagnostics.Where(diagnostic => rules.Contains(diagnostic.Id, StringComparer.Ordinal))];
    }
}
