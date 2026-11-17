namespace AnomalyGuard.Api.Domain.Shared;

/// <summary>Thrown when a domain invariant is violated; the message is safe to show to API clients.</summary>
public class DomainException(string message) : Exception(message);
