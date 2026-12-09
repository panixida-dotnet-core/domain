using Microsoft.CodeAnalysis;

namespace PANiXiDA.Core.Domain.Analyzers.UnitTests.Architecture;

public sealed partial class DomainArchitectureAnalyzerTests
{
    private const string LocationValueObject = """
        public sealed class Address : ValueObject
        {
            private Address() { }
            protected override IEnumerable<object?> GetEqualityComponents() => [];
        }
        """;
    private const string LocationEnumeration = """
        public sealed class Status : Enumeration<Status>
        {
            private Status() : base(1, "Open") { }
        }
        """;
    private const string LocationEvent = "public sealed record Changed : DomainEvent;";

    [Theory(DisplayName = "Value objects, enumerations and events follow their respective folders")]
    [InlineData(LocationValueObject, "Purchases.ValueObjects", "Purchases/ValueObjects/Address.cs", ValueObjectLocationRule, null)]
    [InlineData(LocationValueObject, "Purchases.ValueObjects", "Purchases/Address.cs", ValueObjectLocationRule, "Purchases/ValueObjects/Address.cs")]
    [InlineData(LocationValueObject, "Purchases.Values", "Purchases/Values/Address.cs", ValueObjectLocationRule, "'.ValueObjects' namespace")]
    [InlineData(LocationValueObject, "Common.ValueObjects", "Common/ValueObjects/Address.cs", ValueObjectLocationRule, "entity in namespace 'Sample.Domain.Common'")]
    [InlineData(LocationEnumeration, "Purchases.Enumerations", "Purchases/Enumerations/Status.cs", EnumerationLocationRule, null)]
    [InlineData(LocationEnumeration, "Common.Enumerations", "Common/Enumerations/Status.cs", EnumerationLocationRule, null)]
    [InlineData(LocationEnumeration, "Common.Enumerations", "Common/Enumeration/Status.cs", EnumerationLocationRule, "Common/Enumerations/Status.cs")]
    [InlineData(LocationEnumeration, "Common.Statuses", "Common/Statuses/Status.cs", EnumerationLocationRule, "'.Enumerations' namespace")]
    [InlineData(LocationEnumeration, "Other.Enumerations", "Other/Enumerations/Status.cs", EnumerationLocationRule, "entity in namespace 'Sample.Domain.Other'")]
    [InlineData(LocationEvent, "Events", "Events/Changed.cs", EventLocationRule, null)]
    [InlineData(LocationEvent, "NoOwner.Here.Events", "NoOwner/Here/Events/Changed.cs", EventLocationRule, null)]
    [InlineData(LocationEvent, "Purchases.Events", "Purchases/Changed.cs", EventLocationRule, "Purchases/Events/Changed.cs")]
    [InlineData(LocationEvent, "Purchases.Messages", "Purchases/Messages/Changed.cs", EventLocationRule, "'.Events' namespace")]
    public async Task CategoryLocation_Should_ValidateNamespaceAndSourceFile_When_ATypeUsesDomainConventions(
        string definition, string actualNamespace, string path, string rule, string? message)
    {
        var source = "namespace Sample.Domain." + actualNamespace + ";\n" + definition;
        var compilation = AddLocationSource(CreateLocationCompilation(source, path), LocationOwner, "Purchases/Purchase.cs");

        var diagnostics = await AnalyzeLocationsAsync(compilation);

        if (message is null)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            AssertLocation(diagnostics, rule, message);
        }
    }

    [Theory(DisplayName = "An Events namespace belongs to the current Domain project")]
    [InlineData("Events", "'.Events' namespace")]
    [InlineData("Foreign.Events", "must start with 'Sample.Domain.'")]
    public async Task DomainEventLocation_Should_RequireTheAssemblyPrefix_When_Reported(string actualNamespace, string message)
    {
        var compilation = CreateLocationCompilation("namespace " + actualNamespace + ";\n" + LocationEvent, "Events/Changed.cs");

        AssertLocation(await AnalyzeLocationsAsync(compilation), EventLocationRule, message);
    }

    [Fact(DisplayName = "An abstract enumeration still has a source location convention")]
    public async Task EnumerationLocation_Should_Report_When_AnAbstractEnumerationIsOutsideTheCategory()
    {
        const string source = """
            namespace Sample.Domain.Common;
            public abstract class Status : Enumeration<Status>
            {
                protected Status() : base(1, "Open") { }
            }
            """;

        AssertLocation(await AnalyzeLocationsAsync(CreateLocationCompilation(source, "Common/Status.cs")),
            EnumerationLocationRule, "'.Enumerations' namespace");
    }

    [Theory(DisplayName = "Generated partial declarations do not require their own layout")]
    [InlineData("Events/Changed.cs", false)]
    [InlineData("Other/Changed.cs", true)]
    public async Task DomainEventLocation_Should_UseTheProjectFileInventory_When_ThereIsAGeneratedSibling(string path, bool invalid)
    {
        const string authored = "namespace Sample.Domain.Events; public sealed partial record Changed : DomainEvent;";
        const string generated = "namespace Sample.Domain.Events; public sealed partial record Changed;";
        var compilation = Generate(CreateLocationCompilation(authored, path), generated);

        var diagnostics = await AnalyzeLocationsAsync(compilation);

        if (invalid)
        {
            AssertLocation(diagnostics, EventLocationRule, "Events/Changed.cs");
            Assert.Equal(LocationProject + path, diagnostics[0].Location.SourceTree!.FilePath);
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Fact(DisplayName = "A generated event still needs the expected source file in the project")]
    public async Task DomainEventLocation_Should_Report_When_ThereIsOnlyAGeneratedFile()
    {
        const string source = "namespace Sample.Domain.Events; public sealed record Changed : DomainEvent;";
        var compilation = Generate(CreateLocationCompilation("", "Other.cs"), Imports + "\n" + source);

        AssertLocation(await AnalyzeLocationsAsync(compilation), EventLocationRule, "Events/Changed.cs");
    }

    [Fact(DisplayName = "Event layout requires the expected file to exist in the project")]
    public async Task DomainEventLocation_Should_AcceptAnExistingFile_When_TheEventIsPartial()
    {
        const string source = "namespace Sample.Domain.Events; public sealed partial record Changed : DomainEvent;";
        var compilation = CreateLocationCompilation(source, "Events/EventDeclarations.cs");
        compilation = AddLocationSource(compilation, "namespace Sample.Domain.Events; public sealed partial record Changed;", "Events/Changed.cs");

        Assert.Empty(await AnalyzeLocationsAsync(compilation));
    }
}
