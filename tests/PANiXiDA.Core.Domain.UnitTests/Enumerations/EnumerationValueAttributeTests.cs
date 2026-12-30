using PANiXiDA.Core.Domain.Enumerations;

namespace PANiXiDA.Core.Domain.UnitTests.Enumerations;

public sealed class EnumerationValueAttributeTests
{
    [Theory(DisplayName = "Enumeration value metadata requires a field name")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_WithInvalidMemberName_Throws(string? memberName)
    {
        Func<EnumerationValueAttribute> act = () => new(memberName!, "Active");

        act.Should().Throw<ArgumentException>().WithParameterName(nameof(memberName));
    }

    [Theory(DisplayName = "Enumeration value metadata distinguishes a constant ID from an unknown ID")]
    [InlineData(0)]
    [InlineData(-42)]
    [InlineData(int.MaxValue)]
    public void Constructor_WithId_PreservesIdentifier(int id)
    {
        var unknown = new EnumerationValueAttribute("Unknown", "Unknown");
        var known = new EnumerationValueAttribute("Known", null) { Id = id };

        unknown.HasId.Should().BeFalse();
        unknown.Id.Should().Be(0);
        known.HasId.Should().BeTrue();
        known.Id.Should().Be(id);
    }

    [Fact(DisplayName = "Enumeration value metadata distinguishes zero from an unspecified rank")]
    public void Constructor_WithOptionalMetadata_PreservesValues()
    {
        var unranked = new EnumerationValueAttribute("Active", "Active user");
        var ranked = new EnumerationValueAttribute("Blocked", null, 0);

        unranked.MemberName.Should().Be("Active");
        unranked.DisplayName.Should().Be("Active user");
        unranked.Rank.Should().BeNull();
        ranked.MemberName.Should().Be("Blocked");
        ranked.DisplayName.Should().BeNull();
        ranked.Rank.Should().Be(0);
    }
}
