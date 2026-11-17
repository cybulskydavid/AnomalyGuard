using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Transactions.GetTransaction;

/// <summary>Read model of a stored transaction together with its context snapshot.</summary>
public sealed record TransactionDto(
    Guid Id,
    Guid AccountId,
    string ExternalTransactionId,
    decimal Amount,
    string Currency,
    string MerchantId,
    string? MerchantCategory,
    DateTimeOffset OccurredAt,
    DateTimeOffset ReceivedAt,
    TransactionContextDto Context)
{
    public static TransactionDto From(Transaction transaction) => new(
        transaction.Id,
        transaction.AccountId,
        transaction.ExternalTransactionId,
        transaction.Amount,
        transaction.Currency,
        transaction.MerchantId,
        transaction.MerchantCategory,
        transaction.OccurredAt,
        transaction.ReceivedAt,
        TransactionContextDto.From(transaction.Context));
}

/// <summary>
/// Context snapshot as exposed to API clients. Kept separate from the domain value object, so renaming
/// a domain field cannot silently change the API contract.
/// </summary>
public sealed record TransactionContextDto(
    int SchemaVersion,
    int TransactionsLast5Minutes,
    int TransactionsLastHour,
    int TransactionsLast24Hours,
    decimal AmountSpentTodaySameCurrency,
    double? MinutesSinceLastTransaction,
    bool IsNewMerchant,
    DateTimeOffset CalculatedAt)
{
    public static TransactionContextDto From(TransactionContext context) => new(
        context.SchemaVersion,
        context.TransactionsLast5Minutes,
        context.TransactionsLastHour,
        context.TransactionsLast24Hours,
        context.AmountSpentTodaySameCurrency,
        context.MinutesSinceLastTransaction,
        context.IsNewMerchant,
        context.CalculatedAt);
}
