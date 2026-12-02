using PANiXiDA.Core.Domain.Enumerations;

namespace PANiXiDA.Core.Domain.SourceGenerators.Enumerations.UnitTests.Enumerations;

public sealed partial class EnumerationGeneratedApiTests
{
    [Fact(DisplayName = "GetAll returns declared enumeration values")]
    public void GetAll_ReturnsDeclaredEnumerationValues()
    {
        IReadOnlyList<TestEnumeration> items = TestEnumeration.GetAll();

        items.Should().Equal(TestEnumeration.First, TestEnumeration.Second);
    }

    [Fact(DisplayName = "GetAll returns enumeration values ordered by identifier")]
    public void GetAll_ReturnsEnumerationValuesOrderedByIdentifier()
    {
        IReadOnlyList<UnorderedEnumeration> items = UnorderedEnumeration.GetAll();

        items.Should().Equal(UnorderedEnumeration.First, UnorderedEnumeration.Second);
    }

    [Fact(DisplayName = "GetAll ignores public static fields with another type")]
    public void GetAll_IgnoresFieldsWithAnotherType()
    {
        IReadOnlyList<EnumerationWithIgnoredField> items = EnumerationWithIgnoredField.GetAll();

        items.Should().Equal(EnumerationWithIgnoredField.Item);
    }

    [Fact(DisplayName = "FromId returns matching enumeration value")]
    public void FromId_WhenIdExists_ReturnsMatchingValue()
    {
        TestEnumeration item = TestEnumeration.FromId(2);

        item.Should().BeSameAs(TestEnumeration.Second);
    }

    [Fact(DisplayName = "FromId throws when identifier is unknown")]
    public void FromId_WhenIdIsUnknown_ThrowsInvalidOperationException()
    {
        Action act = () => TestEnumeration.FromId(99);

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("'99' is not a valid id in TestEnumeration");
    }

    [Fact(DisplayName = "FromName returns matching enumeration value")]
    public void FromName_WhenNameExists_ReturnsMatchingValue()
    {
        TestEnumeration item = TestEnumeration.FromName("Second");

        item.Should().BeSameAs(TestEnumeration.Second);
    }

    [Fact(DisplayName = "FromName throws when name is unknown")]
    public void FromName_WhenNameIsUnknown_ThrowsInvalidOperationException()
    {
        Action act = () => TestEnumeration.FromName("Unknown");

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("'Unknown' is not a valid name in TestEnumeration");
    }

    [Theory(DisplayName = "FromName and TryFromName use the same trimmed name lookup")]
    [InlineData("First")]
    [InlineData(" First ")]
    [InlineData("\tFirst\r\n")]
    public void FromName_WithValidName_ReturnsSameValueAsTryFromName(string name)
    {
        var value = TestEnumeration.FromName(name);
        bool found = TestEnumeration.TryFromName(name, out var triedValue);

        found.Should().BeTrue();
        value.Should().BeSameAs(TestEnumeration.First).And.BeSameAs(triedValue);
    }

    [Theory(DisplayName = "FromName throws when the shared name lookup returns false")]
    [InlineData("Unknown")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("first")]
    public void FromName_WithInvalidName_ThrowsWhenTryFromNameReturnsFalse(string name)
    {
        Action act = () => TestEnumeration.FromName(name);
        bool found = TestEnumeration.TryFromName(name, out var triedValue);

        found.Should().BeFalse();
        triedValue.Should().BeNull();
        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"'{name}' is not a valid name in TestEnumeration");
    }

    [Fact(DisplayName = "TryFromId returns matching enumeration value")]
    public void TryFromId_WhenIdExists_ReturnsTrueAndMatchingValue()
    {
        bool result = TestEnumeration.TryFromId(1, out TestEnumeration? item);

        result.Should().BeTrue();
        item.Should().BeSameAs(TestEnumeration.First);
    }

    [Fact(DisplayName = "TryFromId returns false when identifier is unknown")]
    public void TryFromId_WhenIdIsUnknown_ReturnsFalseAndNull()
    {
        bool result = TestEnumeration.TryFromId(99, out TestEnumeration? item);

        result.Should().BeFalse();
        item.Should().BeNull();
    }

    [Fact(DisplayName = "TryFromName trims name and returns matching enumeration value")]
    public void TryFromName_WhenTrimmedNameExists_ReturnsTrueAndMatchingValue()
    {
        bool result = TestEnumeration.TryFromName(" Second ", out TestEnumeration? item);

        result.Should().BeTrue();
        item.Should().BeSameAs(TestEnumeration.Second);
    }

    [Fact(DisplayName = "TryFromName returns false when name is whitespace")]
    public void TryFromName_WhenNameIsWhiteSpace_ReturnsFalseAndNull()
    {
        bool result = TestEnumeration.TryFromName("   ", out TestEnumeration? item);

        result.Should().BeFalse();
        item.Should().BeNull();
    }

    [Fact(DisplayName = "TryFromName returns false when name is unknown")]
    public void TryFromName_WhenNameIsUnknown_ReturnsFalseAndNull()
    {
        bool result = TestEnumeration.TryFromName("Unknown", out TestEnumeration? item);

        result.Should().BeFalse();
        item.Should().BeNull();
    }

    [Fact(DisplayName = "GetAll throws when duplicate identifiers are declared")]
    public void GetAll_WhenDuplicateIdsExist_ThrowsInvalidOperationException()
    {
        Action act = () => DuplicateIdEnumeration.GetAll();

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("Duplicate id '1' in DuplicateIdEnumeration");
    }

    [Fact(DisplayName = "GetAll throws when duplicate names are declared")]
    public void GetAll_WhenDuplicateNamesExist_ThrowsInvalidOperationException()
    {
        Action act = () => DuplicateNameEnumeration.GetAll();

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("Duplicate name 'Same' in DuplicateNameEnumeration");
    }

    private sealed partial class TestEnumeration(int id, string name) : Enumeration<TestEnumeration>(id, name)
    {
        public static readonly TestEnumeration First = new(1, "First");
        public static readonly TestEnumeration Second = new(2, "Second");
    }

    private sealed partial class EnumerationWithIgnoredField(int id, string name)
        : Enumeration<EnumerationWithIgnoredField>(id, name)
    {
        public static readonly EnumerationWithIgnoredField Item = new(1, "Item");
        public static readonly string Ignored = "Ignored";
    }

    private sealed partial class UnorderedEnumeration(int id, string name) : Enumeration<UnorderedEnumeration>(id, name)
    {
        public static readonly UnorderedEnumeration Second = new(2, "Second");
        public static readonly UnorderedEnumeration First = new(1, "First");
    }

    private sealed partial class DuplicateIdEnumeration(int id, string name)
        : Enumeration<DuplicateIdEnumeration>(id, name)
    {
        public static readonly DuplicateIdEnumeration First = new(1, "First");
        public static readonly DuplicateIdEnumeration Second = new(1, "Second");
    }

    private sealed partial class DuplicateNameEnumeration(int id, string name)
        : Enumeration<DuplicateNameEnumeration>(id, name)
    {
        public static readonly DuplicateNameEnumeration First = new(1, "Same");
        public static readonly DuplicateNameEnumeration Second = new(2, "Same");
    }
}
