using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>
/// Value object: snapshot of the account history that preceded a transaction, used as model input.
/// It is calculated once at registration, stored as jsonb on the transaction row and never recalculated.
/// </summary>
/// <remarks>
/// Every window is half-open, [occurredAt - window, occurredAt): only transactions of the same account
/// that occurred strictly earlier count. A transaction with exactly the same OccurredAt is therefore not
/// part of the history, and neither is one that arrives later with an earlier OccurredAt.
/// </remarks>
public sealed record TransactionContext
{
    /// <summary>Version of this set of fields; raise it whenever a field is added, removed or redefined.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Longest window the context looks back; the caller must supply at least this much history.</summary>
    public static readonly TimeSpan HistoryWindow = TimeSpan.FromHours(24);

    /// <summary>
    /// Earliest time whose transactions can affect the context of a transaction at <paramref name="occurredAt"/>.
    /// Clamped to the smallest representable time, so an absurdly early date is rejected by validation
    /// instead of overflowing here.
    /// </summary>
    public static DateTimeOffset HistoryStart(DateTimeOffset occurredAt) =>
        occurredAt - DateTimeOffset.MinValue < HistoryWindow ? DateTimeOffset.MinValue : occurredAt - HistoryWindow;

    /// <summary>The <see cref="CurrentSchemaVersion"/> this snapshot was calculated with.</summary>
    public int SchemaVersion { get; init; }

    public int TransactionsLast5Minutes { get; init; }
    public int TransactionsLastHour { get; init; }
    public int TransactionsLast24Hours { get; init; }

    /// <summary>
    /// Sum of earlier amounts in the transaction's own currency since 00:00 UTC of its day.
    /// Other currencies are ignored, not converted.
    /// </summary>
    public decimal AmountSpentTodaySameCurrency { get; init; }

    /// <summary>Minutes since the previous transaction of the account, however old; null for the first one.</summary>
    public double? MinutesSinceLastTransaction { get; init; }

    /// <summary>True when the account has no earlier transaction with the same merchant.</summary>
    public bool IsNewMerchant { get; init; }

    /// <summary>When the snapshot was taken (UTC); not the time of the transaction.</summary>
    public DateTimeOffset CalculatedAt { get; init; }

    /// <summary>Calculates the snapshot for a transaction occurring at <paramref name="occurredAt"/>.</summary>
    /// <param name="occurredAt">Time of the transaction being registered.</param>
    /// <param name="currency">Currency of the transaction being registered.</param>
    /// <param name="history">
    /// Earlier transactions of the account covering at least <see cref="HistoryWindow"/>; entries at or
    /// after <paramref name="occurredAt"/> are ignored.
    /// </param>
    /// <param name="lastTransactionAt">Time of the previous transaction, which may be older than the window; null if none.</param>
    /// <param name="isNewMerchant">Whether the whole earlier history lacks this merchant.</param>
    /// <param name="calculatedAt">Time the snapshot is taken.</param>
    /// <exception cref="DomainException">The inputs contradict each other.</exception>
    public static TransactionContext Calculate(
        DateTimeOffset occurredAt,
        string currency,
        IReadOnlyCollection<PrecedingTransaction> history,
        DateTimeOffset? lastTransactionAt,
        bool isNewMerchant,
        DateTimeOffset calculatedAt)
    {
        if (lastTransactionAt >= occurredAt)
            throw new DomainException("Last transaction must precede the transaction being registered.");

        if (lastTransactionAt is null && (!isNewMerchant || history.Any(t => t.OccurredAt < occurredAt)))
            throw new DomainException("An account without a previous transaction cannot have history.");

        var preceding = history.Where(t => t.OccurredAt < occurredAt).ToList();
        var startOfDay = new DateTimeOffset(occurredAt.UtcDateTime.Date, TimeSpan.Zero);

        return new TransactionContext
        {
            SchemaVersion = CurrentSchemaVersion,
            TransactionsLast5Minutes = CountSince(preceding, occurredAt, TimeSpan.FromMinutes(5)),
            TransactionsLastHour = CountSince(preceding, occurredAt, TimeSpan.FromHours(1)),
            TransactionsLast24Hours = CountSince(preceding, occurredAt, HistoryWindow),
            AmountSpentTodaySameCurrency = preceding
                .Where(t => t.OccurredAt >= startOfDay && t.Currency == currency)
                .Sum(t => t.Amount),
            MinutesSinceLastTransaction = lastTransactionAt is null
                ? null
                : (occurredAt - lastTransactionAt.Value).TotalMinutes,
            IsNewMerchant = isNewMerchant,
            CalculatedAt = calculatedAt.ToUniversalTime()
        };
    }

    // Compares differences instead of subtracting the window from occurredAt, which could underflow.
    private static int CountSince(List<PrecedingTransaction> preceding, DateTimeOffset occurredAt, TimeSpan window) =>
        preceding.Count(t => occurredAt - t.OccurredAt <= window);
}
