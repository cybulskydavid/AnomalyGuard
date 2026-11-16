using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Accounts;

/// <summary>
/// Aggregate root: an account of a customer, the unit transactions and their history are kept per.
/// Transactions reference it by AccountId only; the account never loads its history into memory.
/// </summary>
public sealed class Account
{
    public Guid Id { get; private set; }
    public Guid CustomerId { get; private set; }

    /// <summary>Identifier of the account in the tenant's own system; unique within the customer.</summary>
    public string ExternalAccountId { get; private set; } = null!;

    /// <summary>Only an <see cref="AccountStatus.Active"/> account accepts new transactions.</summary>
    public AccountStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private Account() { } // EF Core

    /// <summary>Creates an active account.</summary>
    /// <exception cref="DomainException">An id is empty or the external id is blank or too long.</exception>
    public static Account Create(Guid id, Guid customerId, string externalAccountId, DateTimeOffset createdAt) => new()
    {
        Id = Guard.NotEmpty(id, $"{nameof(Account)}{nameof(Id)}"),
        CustomerId = Guard.NotEmpty(customerId, nameof(CustomerId)),
        ExternalAccountId = Guard.RequiredText(externalAccountId, nameof(ExternalAccountId)),
        Status = AccountStatus.Active,
        CreatedAt = createdAt.ToUniversalTime()
    };

    /// <summary>Stops the account from accepting transactions. Its history stays untouched; closing twice is a no-op.</summary>
    public void Close() => Status = AccountStatus.Closed;
}
