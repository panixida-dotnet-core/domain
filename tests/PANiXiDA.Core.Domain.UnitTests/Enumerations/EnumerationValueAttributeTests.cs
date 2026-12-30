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
        Action act = () => new EnumerationValueAttribute(memberName!, "Active");

        act.Should().Throw<ArgumentException>().WithParameterName("memberName");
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
