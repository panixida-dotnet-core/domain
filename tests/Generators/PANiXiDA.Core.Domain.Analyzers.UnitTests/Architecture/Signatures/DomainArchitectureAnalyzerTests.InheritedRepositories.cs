using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using PANiXiDA.Core.Domain.Identifiers;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string RepositoryContracts = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using PANiXiDA.Core.SpecificationPattern.Abstractions;

        namespace PANiXiDA.Core.Domain.Identifiers
        {
            public interface IStronglyTypedId { Guid Value { get; } }
        }

        namespace PANiXiDA.Core.Domain.AggregateRoots
        {
            public interface IAggregateRoot;
        }

        namespace PANiXiDA.Core.SpecificationPattern.Abstractions
        {
            public interface ISpecification<T>;
        }

        namespace PANiXiDA.Core.Domain.Abstractions
        {
            public interface IRepository<TId, TAggregateRoot>
            {
                ValueTask<IAsyncEnumerable<TAggregateRoot>> Find(TId id, CancellationToken cancellationToken);
                TAggregateRoot Filter(ISpecification<TAggregateRoot> specification);
                private static int InternalMethod(string payload) => payload.Length;
            }

            public interface IMetadataRepository : IRepository<Guid, PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot>;
        }
        """;

    private const string RepositoryConsumer = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using PANiXiDA.Core.Domain.Abstractions;
        using PANiXiDA.Core.Domain.AggregateRoots;
        using PANiXiDA.Core.Domain.Identifiers;

        public sealed class Root : IAggregateRoot;

        """;

    [Theory(DisplayName = "Inherited metadata signatures use the repository's closed type arguments")]
    [InlineData("Id, Root", 0)]
    [InlineData("Guid, object", 4)]
    public async Task RepositorySignatures_Should_UseEffectiveTypes_When_ContractComesFromMetadata(string arguments, int expected)
    {
        var compilation = CompileRepositoryConsumer($"public interface IRoots : IRepository<{arguments}>;");

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(expected, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("PDOMAIN011", diagnostic.Id);
            Assert.Equal("IRoots", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
        });
    }

    [Fact(DisplayName = "A repository reports inherited violations once across a diamond")]
    public async Task RepositorySignatures_Should_ReportOnlyAtFirstClosedRepository_When_ContractIsInheritedTwice()
    {
        const string source = """
            public interface ILeft<T> : IRepository<T, Root>;
            public interface IRight<T> : IRepository<T, Root>;
            public interface IRoots : ILeft<Guid>, IRight<Guid>;
            public interface IDerived : IRoots;
            """;
        var compilation = CompileRepositoryConsumer(source);

        var diagnostic = Assert.Single(await AnalyzeAsync(compilation));

        Assert.Equal("PDOMAIN011", diagnostic.Id);
        Assert.Equal("IRoots", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("Find(System.Guid", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains("parameter", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "Unrelated inherited interface members stay outside the repository contract")]
    public async Task RepositorySignatures_Should_IgnoreUnrelatedMixin_When_ItIsNotTheRepositoryContract()
    {
        var compilation = CompileRepositoryConsumer("""
            public interface IMixin { string Fetch(); }
            public interface IRoots : IRepository<Id, Root>, IMixin;
            """);

        Assert.Empty(await AnalyzeAsync(compilation));
    }

    [Fact(DisplayName = "A generated intermediate repository does not hide an inherited contract violation")]
    public async Task RepositorySignatures_Should_ReportAuthoredDescendant_When_ClosedBaseIsGenerated()
    {
        var generated = CSharpSyntaxTree.ParseText("public interface IGenerated : PANiXiDA.Core.Domain.Abstractions.IMetadataRepository;",
            path: "Repository.g.cs", cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CompileRepositoryConsumer("public interface IRoots : IGenerated;").AddSyntaxTrees(generated);

        var diagnostic = Assert.Single(await AnalyzeAsync(compilation));

        Assert.Equal("PDOMAIN011", diagnostic.Id);
        Assert.Equal("IRoots", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
    }

    [Fact(DisplayName = "A redeclared repository member reports its violation once")]
    public async Task RepositorySignatures_Should_NotDuplicateDiagnostic_When_SameSignatureIsRedeclared()
    {
        var compilation = CompileRepositoryConsumer("""
            public interface IRoots : IRepository<Guid, Root>
            {
                new System.Threading.Tasks.ValueTask<System.Collections.Generic.IAsyncEnumerable<Root>> Find(
                    Guid key, System.Threading.CancellationToken cancellationToken);
            }
            """);

        var diagnostic = Assert.Single(await AnalyzeAsync(compilation));

        Assert.Equal("PDOMAIN011", diagnostic.Id);
        Assert.Equal("key", diagnostic.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan));
    }

    [Fact(DisplayName = "Invalid source contract declarations do not report again when inherited")]
    public async Task RepositorySignatures_Should_ReportSourceContractMethodOnlyOnce_When_ViolationsAlreadyExist()
    {
        var compilation = CompileSourceRepositoryConsumer("public interface IRoots : IRepository<Guid, object>;", RepositoryContracts);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DomainContract.cs", diagnostic.Location.SourceTree!.FilePath));
    }

    [Fact(DisplayName = "A valid open constraint can become invalid after repository type substitution")]
    public async Task RepositorySignatures_Should_ReportNewViolations_When_SourceContractIsClosed()
    {
        var contracts = RepositoryContracts.Replace("public interface IRepository<TId, TAggregateRoot>",
            "public interface IRepository<TId, TAggregateRoot> where TId : PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId "
                + "where TAggregateRoot : PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot",
            StringComparison.Ordinal)
            .Replace("public interface IMetadataRepository : IRepository<Guid, PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot>;",
                "", StringComparison.Ordinal);
        const string source = """
            public sealed class DualRoleRoot : IAggregateRoot, PANiXiDA.Core.SpecificationPattern.Abstractions.ISpecification<Guid>;
            public interface IRoots : IRepository<Id, DualRoleRoot>;
            """;
        var diagnostics = await AnalyzeAsync(CompileSourceRepositoryConsumer(source, contracts));

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("Consumer.cs", diagnostic.Location.SourceTree!.FilePath));
    }

    [Fact(DisplayName = "Types with the same qualified name in different assemblies keep distinct signatures")]
    public async Task RepositorySignatures_Should_ValidateBothContracts_When_ArgumentsUseAssemblyAliases()
    {
        var references = GetRepositoryReferences().ToArray();
        var contracts = EmitReference(RepositoryContracts, references);
        var good = EmitReference("namespace Sample; public sealed class Model : PANiXiDA.Core.Domain.AggregateRoots.IAggregateRoot;",
            [.. references, contracts], "AllowedModel").WithAliases(["good"]);
        var bad = EmitReference("namespace Sample; public sealed class Model;", references, "InvalidModel").WithAliases(["bad"]);
        const string aliases = "extern alias good; extern alias bad;\n";
        const string repository = """
            public interface IRoots : IRepository<Id, good::Sample.Model>, IRepository<Id, bad::Sample.Model>;
            """;
        var compilation = CreateCompilation(aliases + RepositoryConsumer + Identifier + "\n" + repository,
            references: [.. references, contracts, good, bad]);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("PDOMAIN011", diagnostic.Id));
    }

    [Fact(DisplayName = "Renaming a method type parameter does not duplicate a redeclared signature")]
    public async Task RepositorySignatures_Should_MatchGenericParameterOrdinals_When_ARepositoryRedeclaresAMethod()
    {
        const string addedMethod = "T Pick<T>(TId id, T value) where T : PANiXiDA.Core.Domain.Identifiers.IStronglyTypedId;";
        var contract = RepositoryContracts.Replace("private static int InternalMethod", addedMethod + "\n        private static int InternalMethod",
            StringComparison.Ordinal);
        var compilation = CompileRepositoryConsumer("""
            public interface IRoots : IRepository<Guid, Root>
            {
                new TValue Pick<TValue>(Guid key, TValue input) where TValue : IStronglyTypedId;
            }
            """, contract);

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("PDOMAIN011", diagnostic.Id));
    }

    [Theory(DisplayName = "Overloaded repository methods leave distinct inherited signatures visible")]
    [InlineData("ValueTask<IAsyncEnumerable<Root>> Find<T>(Guid id, CancellationToken token);", 2)]
    [InlineData("ref readonly Root Find(Guid id, CancellationToken token);", 2)]
    [InlineData("ValueTask<IAsyncEnumerable<Root>> Find(Guid id);", 2)]
    [InlineData("ValueTask<IAsyncEnumerable<Root>> Find(ref Guid id, CancellationToken token);", 2)]
    [InlineData("Task<Root> Find(Guid id, CancellationToken token);", 2)]
    [InlineData("ValueTask<IAsyncEnumerable<Root>> Find(Id id, CancellationToken token);", 1)]
    public async Task RepositorySignatures_Should_KeepDistinctOverloads_When_ARepositoryHasSimilarMethods(string declaration, int expected)
    {
        var compilation = CompileRepositoryConsumer("public interface IRoots : IRepository<Guid, Root> { " + declaration + " }");

        var diagnostics = await AnalyzeAsync(compilation);

        Assert.Equal(expected, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("PDOMAIN011", diagnostic.Id));
    }

    private static CSharpCompilation CompileSourceRepositoryConsumer(string source, string contracts)
    {
        var tree = CSharpSyntaxTree.ParseText(contracts, path: "DomainContract.cs",
            cancellationToken: TestContext.Current.CancellationToken);

        return CreateCompilation(RepositoryConsumer + Identifier + "\n" + source, references: GetRepositoryReferences())
            .AddSyntaxTrees(tree);
    }

    private static CSharpCompilation CompileRepositoryConsumer(string source, string contractSource = RepositoryContracts)
    {
        var references = GetRepositoryReferences().ToArray();
        var contracts = EmitReference(contractSource, references);

        return CreateCompilation(RepositoryConsumer + Identifier + "\n" + source, references: [.. references, contracts]);
    }

    private static IEnumerable<MetadataReference> GetRepositoryReferences() =>
        References.Where(reference => reference.Display != typeof(IStronglyTypedId).Assembly.Location);
}
