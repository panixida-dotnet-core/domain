namespace PANiXiDA.Core.Domain.Enumerations;

/// <summary>
/// Exposes constant constructor arguments for a declared enumeration field to consumers of the compiled type.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class EnumerationValueAttribute : Attribute
{
    private readonly int? _id;

    /// <summary>Describes a field without a known rank.</summary>
    /// <param name="memberName">The name of the static field declaring the value.</param>
    /// <param name="displayName">The display label, if known.</param>
    public EnumerationValueAttribute(string memberName, string? displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memberName);
        MemberName = memberName;
        DisplayName = displayName;
    }

    /// <summary>Describes a field with a known rank.</summary>
    /// <param name="memberName">The name of the static field declaring the value.</param>
    /// <param name="displayName">The display label, if known.</param>
    /// <param name="rank">The sort rank.</param>
    public EnumerationValueAttribute(string memberName, string? displayName, int rank)
        : this(memberName, displayName)
    {
        Rank = rank;
    }

    /// <summary>Gets the declared field name, independent of the runtime enumeration name.</summary>
    public string MemberName { get; }

    /// <summary>Gets whether the constructor supplied a constant identifier, including zero.</summary>
    public bool HasId => _id.HasValue;

    /// <summary>Gets the identifier, or zero when <see cref="HasId"/> is false.</summary>
    public int Id
    {
        get => _id.GetValueOrDefault();
        init => _id = value;
    }

    /// <summary>Gets the display label, or <see langword="null"/> if unavailable.</summary>
    public string? DisplayName { get; }

    /// <summary>Gets the sort rank, or <see langword="null"/> if unavailable.</summary>
    public int? Rank { get; }
}
