namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Provider-independent signal that a write was rejected by a unique constraint.</summary>
public sealed class UniqueConstraintViolationException(string? constraintName, Exception innerException)
    : Exception($"Unique constraint '{constraintName}' was violated.", innerException)
{
    public string? ConstraintName { get; } = constraintName;
}
