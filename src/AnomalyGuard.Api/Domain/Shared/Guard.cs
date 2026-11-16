namespace AnomalyGuard.Api.Domain.Shared;

/// <summary>
/// Invariant checks shared by the entity factories; every failure is a <see cref="DomainException"/>.
/// Callers pass the field name with <c>nameof</c>, so messages follow renames.
/// </summary>
internal static class Guard
{
    /// <summary>Longest accepted name or external identifier; the database columns use the same limit.</summary>
    public const int MaxTextLength = 100;

    public static Guid NotEmpty(Guid value, string name) =>
        value == Guid.Empty ? throw new DomainException($"{name} is required.") : value;

    public static DateTimeOffset NotDefault(DateTimeOffset value, string name) =>
        value == default ? throw new DomainException($"{name} is required.") : value;

    /// <summary>Rejects blank text and text longer than <paramref name="maxLength"/>.</summary>
    public static string RequiredText(string? value, string name, int maxLength = MaxTextLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new DomainException($"{name} is required.");

        return OptionalText(value, name, maxLength)!;
    }

    /// <summary>Treats blank text as absent (null) and rejects text longer than <paramref name="maxLength"/>.</summary>
    public static string? OptionalText(string? value, string name, int maxLength = MaxTextLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Length > maxLength
            ? throw new DomainException($"{name} must be at most {maxLength} characters long.")
            : value;
    }
}
