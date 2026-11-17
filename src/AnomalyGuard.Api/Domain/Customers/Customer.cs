using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Customers;

/// <summary>
/// Aggregate root: a customer of one tenant, grouping that customer's accounts. It is the only entity
/// that carries <see cref="TenantId"/>, so tenant scoping of accounts and transactions always goes through it.
/// </summary>
public sealed class Customer
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }

    /// <summary>Identifier of the customer in the tenant's own system; unique within the tenant.</summary>
    public string ExternalCustomerId { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    private Customer() { } // EF Core

    /// <exception cref="DomainException">An id is empty or the external id is blank or too long.</exception>
    public static Customer Create(Guid id, Guid tenantId, string externalCustomerId, DateTimeOffset createdAt) => new()
    {
        Id = Guard.NotEmpty(id, $"{nameof(Customer)}{nameof(Id)}"),
        TenantId = Guard.NotEmpty(tenantId, nameof(TenantId)),
        ExternalCustomerId = Guard.RequiredText(externalCustomerId, nameof(ExternalCustomerId)),
        CreatedAt = createdAt.ToUniversalTime()
    };
}
