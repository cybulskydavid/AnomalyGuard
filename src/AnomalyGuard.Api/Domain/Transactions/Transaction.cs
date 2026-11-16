using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>
/// Aggregate root: a payment recorded on an account. It is a historical fact, immutable after INSERT,
/// so it has no mutating methods. The analysis result is a separate row and never changes the transaction.
/// </summary>
public sealed class Transaction
{
    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }

    /// <summary>Identifier of the transaction in the tenant's own system; unique within the account.</summary>
    public string ExternalTransactionId { get; private set; } = null!;

    /// <summary>Always positive, expressed in <see cref="Currency"/>.</summary>
    public decimal Amount { get; private set; }

    /// <summary>Three upper-case letters in ISO 4217 format. Amounts of different currencies are never summed.</summary>
    public string Currency { get; private set; } = null!;

    public string MerchantId { get; private set; } = null!;
    public string? MerchantCategory { get; private set; }

    /// <summary>When the payment happened according to the source system (UTC). Defines its place in the account history.</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>When AnomalyGuard accepted the transaction (UTC).</summary>
    public DateTimeOffset ReceivedAt { get; private set; }

    /// <summary>Snapshot of the account history that preceded this transaction, taken once at registration.</summary>
    public TransactionContext Context { get; private set; } = null!;

    private Transaction() { } // EF Core

    /// <summary>Creates a transaction with a new time-ordered id. Timestamps are normalised to UTC.</summary>
    /// <exception cref="DomainException">An invariant described on the properties is violated.</exception>
    public static Transaction Create(
        Guid accountId,
        string externalTransactionId,
        decimal amount,
        string currency,
        string merchantId,
        string? merchantCategory,
        DateTimeOffset occurredAt,
        DateTimeOffset receivedAt,
        TransactionContext context)
    {
        if (amount <= 0)
            throw new DomainException($"{nameof(Amount)} must be positive.");

        if (currency is not { Length: 3 } || !currency.All(c => c is >= 'A' and <= 'Z'))
            throw new DomainException($"{nameof(Currency)} must be a three-letter upper-case ISO 4217 code.");

        ArgumentNullException.ThrowIfNull(context);

        return new Transaction
        {
            Id = Guid.CreateVersion7(),
            AccountId = Guard.NotEmpty(accountId, nameof(AccountId)),
            ExternalTransactionId = Guard.RequiredText(externalTransactionId, nameof(ExternalTransactionId)),
            Amount = amount,
            Currency = currency,
            MerchantId = Guard.RequiredText(merchantId, nameof(MerchantId)),
            MerchantCategory = Guard.OptionalText(merchantCategory, nameof(MerchantCategory)),
            OccurredAt = Guard.NotDefault(occurredAt, nameof(OccurredAt)).ToUniversalTime(),
            ReceivedAt = Guard.NotDefault(receivedAt, nameof(ReceivedAt)).ToUniversalTime(),
            Context = context
        };
    }
}
