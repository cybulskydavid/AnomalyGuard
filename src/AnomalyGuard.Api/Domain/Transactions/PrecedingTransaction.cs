namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>Minimal view of an earlier transaction of the same account, used to calculate the context.</summary>
public sealed record PrecedingTransaction(DateTimeOffset OccurredAt, decimal Amount, string Currency);
