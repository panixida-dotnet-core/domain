using PANiXiDA.Core.Domain.Enumerations;

namespace PANiXiDA.Core.Domain.UnitTests.Enumerations;

public sealed class EnumerationTests
{
    [Fact(DisplayName = "Enumeration exposes identifier and name with rank unset by default")]
    public void Properties_ReturnConstructorValues()
    {
        TestEnumeration item = TestEnumeration.First;

        int id = item.Id;
        string name = item.Name;
        int? rank = item.Rank;

        id.Should().Be(1);
        name.Should().Be("First");
        rank.Should().BeNull();
    }

    [Fact(DisplayName = "Enumeration rank does not affect equality or comparison")]
    public void EqualityAndComparison_WithRanks_UseIdentifier()
    {
        RankedEnumeration first = RankedEnumeration.First;
        var sameId = new RankedEnumeration(first.Id, "Renamed", rank: 0);
        RankedEnumeration second = RankedEnumeration.Second;

        int comparison = first.CompareTo(second);

        first.Should().Be(sameId);
        (first == sameId).Should().BeTrue();
        first.GetHashCode().Should().Be(sameId.GetHashCode());
        first.CompareTo(sameId).Should().Be(0);
        comparison.Should().BeLessThan(0);
    }

    [Fact(DisplayName = "ToString returns enumeration name")]
    public void ToString_ReturnsName()
    {
        string result = TestEnumeration.First.ToString();

        result.Should().Be("First");
    }

    [Fact(DisplayName = "Equals returns true for the same reference")]
    public void Equals_WhenSameReference_ReturnsTrue()
    {
        bool result = TestEnumeration.First.Equals(TestEnumeration.First);

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Equals returns true for another value with same identifier")]
    public void Equals_WhenIdentifiersAreEqual_ReturnsTrue()
    {
        bool result = DuplicateIdEnumeration.First.Equals(DuplicateIdEnumeration.Second);

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Equals returns false for null")]
    public void Equals_WhenOtherIsNull_ReturnsFalse()
    {
        bool result = TestEnumeration.First.Equals(null);

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Equals returns false for another identifier")]
    public void Equals_WhenIdentifiersAreDifferent_ReturnsFalse()
    {
        bool result = TestEnumeration.First.Equals(TestEnumeration.Second);

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Object Equals returns true for matching enumeration value")]
    public void ObjectEquals_WhenObjectIsEnumeration_ReturnsTrue()
    {
        bool result = TestEnumeration.First.Equals((object)TestEnumeration.First);

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Object Equals returns false for another object type")]
    public void ObjectEquals_WhenObjectIsAnotherType_ReturnsFalse()
    {
        bool result = TestEnumeration.First.Equals("First");

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "GetHashCode returns same value for same enumeration type and identifier")]
    public void GetHashCode_WhenIdentifierIsSame_ReturnsSameValue()
    {
        int firstHash = DuplicateIdEnumeration.First.GetHashCode();
        int secondHash = DuplicateIdEnumeration.Second.GetHashCode();

        firstHash.Should().Be(secondHash);
    }

    [Fact(DisplayName = "CompareTo returns one when other value is null")]
    public void CompareTo_WhenOtherIsNull_ReturnsOne()
    {
        int result = TestEnumeration.First.CompareTo(null);

        result.Should().Be(1);
    }

    [Fact(DisplayName = "CompareTo compares values by identifier")]
    public void CompareTo_WhenOtherExists_UsesIdentifier()
    {
        int result = TestEnumeration.First.CompareTo(TestEnumeration.Second);

        result.Should().BeNegative();
    }

    [Fact(DisplayName = "Equality operator returns true for same reference")]
    public void EqualityOperator_WhenSameReference_ReturnsTrue()
    {
        TestEnumeration left = TestEnumeration.First;
        TestEnumeration right = left;

        bool result = left == right;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Equality operator returns true for equal identifiers")]
    public void EqualityOperator_WhenIdentifiersAreEqual_ReturnsTrue()
    {
        bool result = DuplicateIdEnumeration.First == DuplicateIdEnumeration.Second;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Equality operator returns false when left value is null")]
    public void EqualityOperator_WhenLeftIsNull_ReturnsFalse()
    {
        TestEnumeration? left = null;

        bool result = left == TestEnumeration.First;

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Equality operator returns false when right value is null")]
    public void EqualityOperator_WhenRightIsNull_ReturnsFalse()
    {
        TestEnumeration? right = null;

        bool result = TestEnumeration.First == right;

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Equality operator returns false for different identifiers")]
    public void EqualityOperator_WhenIdentifiersAreDifferent_ReturnsFalse()
    {
        bool result = TestEnumeration.First == TestEnumeration.Second;

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Inequality operator returns false for equal values")]
    public void InequalityOperator_WhenValuesAreEqual_ReturnsFalse()
    {
        TestEnumeration left = TestEnumeration.First;
        TestEnumeration right = left;

        bool result = left != right;

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Inequality operator returns true for different values")]
    public void InequalityOperator_WhenValuesAreDifferent_ReturnsTrue()
    {
        bool result = TestEnumeration.First != TestEnumeration.Second;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Less than operator handles same reference")]
    public void LessThanOperator_WhenSameReference_ReturnsFalse()
    {
        TestEnumeration left = TestEnumeration.First;
        TestEnumeration right = left;

        bool result = left < right;

        result.Should().BeFalse();
    }

    [Fact(DisplayName = "Less than operator returns true when left is null")]
    public void LessThanOperator_WhenLeftIsNull_ReturnsTrue()
    {
        TestEnumeration? left = null;

        bool result = left < TestEnumeration.First;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Less than operator compares identifiers")]
    public void LessThanOperator_WhenLeftIdentifierIsLower_ReturnsTrue()
    {
        bool result = TestEnumeration.First < TestEnumeration.Second;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Less than or equal operator handles same reference")]
    public void LessThanOrEqualOperator_WhenSameReference_ReturnsTrue()
    {
        TestEnumeration left = TestEnumeration.First;
        TestEnumeration right = left;

        bool result = left <= right;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Less than or equal operator returns true when left is null")]
    public void LessThanOrEqualOperator_WhenLeftIsNull_ReturnsTrue()
    {
        TestEnumeration? left = null;

        bool result = left <= TestEnumeration.First;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Less than or equal operator compares identifiers")]
    public void LessThanOrEqualOperator_WhenLeftIdentifierIsLower_ReturnsTrue()
    {
        bool result = TestEnumeration.First <= TestEnumeration.Second;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Greater than operator returns true when right is null")]
    public void GreaterThanOperator_WhenRightIsNull_ReturnsTrue()
    {
        TestEnumeration? right = null;

        bool result = TestEnumeration.First > right;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Greater than operator compares identifiers")]
    public void GreaterThanOperator_WhenLeftIdentifierIsHigher_ReturnsTrue()
    {
        bool result = TestEnumeration.Second > TestEnumeration.First;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Greater than or equal operator returns true when right is null")]
    public void GreaterThanOrEqualOperator_WhenRightIsNull_ReturnsTrue()
    {
        TestEnumeration? right = null;

        bool result = TestEnumeration.First >= right;

        result.Should().BeTrue();
    }

    [Fact(DisplayName = "Greater than or equal operator compares identifiers")]
    public void GreaterThanOrEqualOperator_WhenLeftIdentifierIsHigher_ReturnsTrue()
    {
        bool result = TestEnumeration.Second >= TestEnumeration.First;

        result.Should().BeTrue();
    }

    private sealed class TestEnumeration(int id, string name) : Enumeration<TestEnumeration>(id, name)
    {
        public static readonly TestEnumeration First = new(1, "First");
        public static readonly TestEnumeration Second = new(2, "Second");
    }
    private sealed class RankedEnumeration(int id, string name, int? rank)
        : Enumeration<RankedEnumeration>(id, name, rank)
    {
        public static readonly RankedEnumeration First = new(1, "First", rank: 20);
        public static readonly RankedEnumeration Second = new(2, "Second", rank: 10);
    }

    private sealed class DuplicateIdEnumeration(int id, string name) : Enumeration<DuplicateIdEnumeration>(id, name)
    {
        public static readonly DuplicateIdEnumeration First = new(1, "First");
        public static readonly DuplicateIdEnumeration Second = new(1, "Second");
    }
}
