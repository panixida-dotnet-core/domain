using System.Collections.Immutable;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string EntityLocationRule = "PDOMAIN022";
    private const string ValueObjectLocationRule = "PDOMAIN023";
    private const string EnumerationLocationRule = "PDOMAIN024";
    private const string EventLocationRule = "PDOMAIN025";
    private const string LocationProject = "/workspace/Sample.Domain/";
    private const string LocationProjectProperty = "build_property.ProjectDir";
    private const string LocationOwner = """
        namespace Sample.Domain.Purchases;
        public sealed class Purchase : IAggregateRoot
        {
            private Purchase() { }
            public IReadOnlyCollection<DomainEvent> GetDomainEvents() => [];
            public void ClearDomainEvents() { }
        }
        """;

    [Theory(DisplayName = "Entity folders use the plural of the declared name")]
    [InlineData("Person", "People")]
    [InlineData("Child", "Children")]
    [InlineData("PurchaseLine", "PurchaseLines")]
    [InlineData("Party", "Parties")]
    [InlineData("Status", "Statuses")]
    [InlineData("Bus", "Buses")]
    [InlineData("bus", "buses")]
    [InlineData("Fish", "Fish")]
    [InlineData("S", "Ss")]
    [InlineData("News", "News")]
    public async Task EntityLocation_Should_AcceptEnglishPlurals_When_LocatedUnderAnOwner(string name, string plural)
    {
        var source = $$"""
            namespace Sample.Domain.Purchases.Entities.{{plural}};
            public sealed class {{name}} : IEntity { private {{name}}() { } }
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, $"Purchases/Entities/{plural}/{name}.cs"),
            LocationOwner, "Purchases/Purchase.cs");

        Assert.Empty(await AnalyzeLocationsAsync(compilation));
    }

    [Theory(DisplayName = "Entity name, file and owner violations are reported independently")]
    [InlineData("Purchases.Entities.Persons", "Purchases/Entities/Persons/Person.cs", "Entities.People")]
    [InlineData("Purchases.Entities.People", "Purchases/Entities/Person.cs", "Purchases/Entities/People/Person.cs")]
    [InlineData("Purchases.Entities.People", "Purchases/Entities/People/People.cs", "Purchases/Entities/People/Person.cs")]
    [InlineData("Other.Entities.People", "Other/Entities/People/Person.cs", "entity in namespace 'Sample.Domain.Other'")]
    [InlineData("People", "People/Person.cs", "Entities.People")]
    public async Task EntityLocation_Should_ReportMismatches_When_ARequirementIsViolated(string actualNamespace, string path, string message)
    {
        var source = $$"""
            namespace Sample.Domain.{{actualNamespace}};
            public sealed class Person : IEntity { private Person() { } }
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, path), LocationOwner, "Purchases/Purchase.cs");

        AssertLocation(await AnalyzeLocationsAsync(compilation), EntityLocationRule, message);
    }

    [Fact(DisplayName = "An entity with a plural name does not match the singular naming convention")]
    public async Task EntityLocation_Should_ReportTheName_When_APluralTypeUsesItsMatchingFolder()
    {
        const string source = """
            namespace Sample.Domain.Purchases.Entities.People;
            public sealed class People : IEntity { private People() { } }
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, "Purchases/Entities/People/People.cs"),
            LocationOwner, "Purchases/Purchase.cs");

        AssertLocation(await AnalyzeLocationsAsync(compilation), EntityLocationRule, "Entities.Peoples");
    }

    [Fact(DisplayName = "Generic entity naming follows the name exposed by reflection")]
    public async Task EntityLocation_Should_UseTheReflectedName_When_TheTypeIsGeneric()
    {
        const string source = """
            namespace Sample.Domain.Purchases.Entities.Lines;
            public sealed class Line<T> : IEntity { private Line() { } }
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, "Purchases/Entities/Lines/Line.cs"),
            LocationOwner, "Purchases/Purchase.cs");

        AssertLocation(await AnalyzeLocationsAsync(compilation), EntityLocationRule, "Entities.Line`1s");
    }

    [Fact(DisplayName = "An owner namespace with only an abstract entity or interface does not qualify")]
    public async Task EntityLocation_Should_RequireAConcreteOwner_When_NamespaceContainsOtherTypes()
    {
        const string source = """
            namespace Sample.Domain.Other.Entities.People;
            public sealed class Person : IEntity { private Person() { } }
            """;
        const string nonOwners = """
            namespace Sample.Domain.Other;
            public abstract class Owner : IEntity;
            public interface IMarker;
            """;
        var compilation = AddLocationSource(CreateLocationCompilation(source, "Other/Entities/People/Person.cs"),
            nonOwners, "Other/Owner.cs");

        AssertLocation(await AnalyzeLocationsAsync(compilation), EntityLocationRule, "entity in namespace 'Sample.Domain.Other'");
    }

    [Fact(DisplayName = "Owned types may belong to an entity nested under another owner")]
    public async Task TypeLocations_Should_AcceptNestedOwners_When_TheOwnerNamespaceContainsAnEntity()
    {
        const string person = """
            namespace Sample.Domain.Purchases.Entities.People;
            public static class Container
            {
                public sealed class Person : IEntity { private Person() { } }
            }
            """;
        const string child = """
            namespace Sample.Domain.Purchases.Entities.People.Entities.Children;
            public sealed class Child : IEntity { private Child() { } }
            """;
        const string value = """
            namespace Sample.Domain.Purchases.Entities.People.ValueObjects;
            public sealed class Address : ValueObject
            {
                private Address() { }
                protected override IEnumerable<object?> GetEqualityComponents() => [];
            }
            """;
        var compilation = CreateLocationCompilation(LocationOwner, "Purchases/Purchase.cs");
        compilation = AddLocationSource(compilation, person, "Purchases/Entities/People/Person.cs");
        compilation = AddLocationSource(compilation, child, "Purchases/Entities/People/Entities/Children/Child.cs");
        compilation = AddLocationSource(compilation, value, "Purchases/Entities/People/ValueObjects/Address.cs");

        Assert.Empty(await AnalyzeLocationsAsync(compilation));
    }

    [Theory(DisplayName = "Owners can come from referenced Domain assemblies")]
    [InlineData("Owner.Domain", true)]
    [InlineData("Owner.Application", false)]
    public async Task TypeLocations_Should_FindOnlyDomainOwners_When_TheOwnerIsInMetadata(string ownerAssembly, bool allowed)
    {
        const string source = """
            namespace Sample.Domain.Purchases.ValueObjects;
            public sealed class Address : ValueObject
            {
                private Address() { }
                protected override IEnumerable<object?> GetEqualityComponents() => [];
            }
            """;
        var reference = EmitReference(Imports + "\n" + LocationOwner, assemblyName: ownerAssembly);
        var compilation = CreateLocationCompilation(source, "Purchases/ValueObjects/Address.cs").AddReferences(reference);

        var diagnostics = await AnalyzeLocationsAsync(compilation);

        if (allowed)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            AssertLocation(diagnostics, ValueObjectLocationRule, "entity in namespace 'Sample.Domain.Purchases'");
        }
    }

    [Theory(DisplayName = "Type layout applies to consumer Domain projects")]
    [InlineData("PANiXiDA.Core.Domain")]
    [InlineData("Sample.Application")]
    public async Task TypeLocations_Should_SkipOtherProjects_When_TheyHaveAnInvalidLayout(string assemblyName)
    {
        var compilation = CreateLocationCompilation("public sealed record Changed : DomainEvent;", "Changed.cs").WithAssemblyName(assemblyName);

        Assert.Empty(await AnalyzeLocationsAsync(compilation));
    }

    private static CSharpCompilation CreateLocationCompilation(string source, string path) =>
        CreateCompilation(Imports + "\n" + source, DomainAssembly, LocationProject + path);

    private static CSharpCompilation AddLocationSource(CSharpCompilation compilation, string source, string path) =>
        compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Imports + "\n" + source, path: LocationProject + path,
            cancellationToken: TestContext.Current.CancellationToken));

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeLocationsAsync(CSharpCompilation compilation)
    {
        var diagnostics = await AnalyzeAsync(compilation, options: new AnalyzerOptions([], new LocationOptionsProvider()));
        return [.. diagnostics.Where(diagnostic => diagnostic.Id is EntityLocationRule or ValueObjectLocationRule or EnumerationLocationRule or EventLocationRule)];
    }

    private static void AssertLocation(ImmutableArray<Diagnostic> diagnostics, string rule, string message)
    {
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(rule, diagnostic.Id);
        Assert.Contains(message, diagnostic.GetMessage().Replace('\\', '/'), StringComparison.Ordinal);
    }

    private sealed class LocationOptionsProvider : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new LocationOptions();

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
    }

    private sealed class LocationOptions : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value)
        {
            value = LocationProject;
            return key == LocationProjectProperty;
        }
    }
}
