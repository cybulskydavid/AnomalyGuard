namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>What is known about an account before a given moment; the input for a <see cref="TransactionContext"/>.</summary>
/// <param name="Recent">Earlier transactions within <see cref="TransactionContext.HistoryWindow"/>.</param>
/// <param name="LastTransactionAt">Time of the previous transaction, which may be older than the window; null if none.</param>
/// <param name="MerchantSeen">Whether any earlier transaction, however old, was with the same merchant.</param>
public sealed record AccountHistory(
    IReadOnlyCollection<PrecedingTransaction> Recent,
    DateTimeOffset? LastTransactionAt,
    bool MerchantSeen);

/// <summary>Minimal view of an earlier transaction of the same account.</summary>
public sealed record PrecedingTransaction(DateTimeOffset OccurredAt, decimal Amount, string Currency);
