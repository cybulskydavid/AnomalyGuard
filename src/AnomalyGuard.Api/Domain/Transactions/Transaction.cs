using System.Globalization;
using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>
/// Aggregate root: a payment recorded on an account. It is a historical fact, immutable after INSERT,
/// so it has no mutating methods. The analysis result is a separate row and never changes the transaction.
/// </summary>
public sealed class Transaction
{
    /// <summary>Largest accepted amount; the database column and its check constraint use the same limit.</summary>
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;

    /// <summary>Number of decimal places an amount may use. One policy for every currency in this demo.</summary>
    public const int AmountDecimalPlaces = 2;

    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }

    /// <summary>Identifier of the transaction in the tenant's own system; unique within the account.</summary>
    public string ExternalTransactionId { get; private set; } = null!;

    /// <summary>Positive amount up to <see cref="MaxAmount"/>, with at most <see cref="AmountDecimalPlaces"/> decimal places, expressed in <see cref="Currency"/>.</summary>
    public decimal Amount { get; private set; }

    /// <summary>Three upper-case letters in ISO 4217 format. Amounts of different currencies are never summed.</summary>
    public string Currency { get; private set; } = null!;

    public string MerchantId { get; private set; } = null!;
    public string? MerchantCategory { get; private set; }

    /// <summary>
    /// When the payment happened according to the source system (UTC, whole microseconds). Defines its place in
    /// the account history.
    /// </summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>When AnomalyGuard accepted the transaction (UTC).</summary>
    public DateTimeOffset ReceivedAt { get; private set; }

    /// <summary>Snapshot of the account history that preceded this transaction, taken once at registration.</summary>
    public TransactionContext Context { get; private set; } = null!;

    private Transaction() { } // EF Core

    /// <summary>
    /// Cuts a time to whole microseconds, the precision PostgreSQL stores; .NET's is ten times finer. The
    /// context is then calculated with the time that is stored, and the last tick of the year 9999 is an
    /// ordinary time: Npgsql writes <see cref="DateTimeOffset.MaxValue"/> as "infinity".
    /// </summary>
    public static DateTimeOffset AtStoredPrecision(DateTimeOffset time) =>
        time.AddTicks(-(time.Ticks % TimeSpan.TicksPerMicrosecond));

    /// <summary>Creates a transaction with a new time-ordered id. Timestamps are normalised to UTC.</summary>
    /// <exception cref="DomainException">An invariant described on the properties is violated.</exception>
    public static Transaction Create(
        Guid accountId,
        string? externalTransactionId,
        decimal amount,
        string? currency,
        string? merchantId,
        string? merchantCategory,
        DateTimeOffset occurredAt,
        DateTimeOffset receivedAt,
        TransactionContext context)
    {
        if (amount <= 0)
            throw new DomainException($"{nameof(Amount)} must be positive.");

        if (amount > MaxAmount)
            throw new DomainException(
                $"{nameof(Amount)} must not exceed {MaxAmount.ToString(CultureInfo.InvariantCulture)}.");

        // Rejected rather than rounded: the stored fact must be exactly what the client sent.
        if (decimal.Round(amount, AmountDecimalPlaces) != amount)
            throw new DomainException($"{nameof(Amount)} must have at most {AmountDecimalPlaces} decimal places.");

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
            OccurredAt = AtStoredPrecision(Guard.NotDefault(occurredAt, nameof(OccurredAt)).ToUniversalTime()),
            ReceivedAt = Guard.NotDefault(receivedAt, nameof(ReceivedAt)).ToUniversalTime(),
            Context = context
        };
    }
}
