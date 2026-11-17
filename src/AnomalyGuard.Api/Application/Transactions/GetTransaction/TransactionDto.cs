using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Transactions.GetTransaction;

/// <summary>Read model of a stored transaction with its context snapshot and, once stored, its analysis.</summary>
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
    TransactionContextDto Context,
    AnalysisDto? Analysis)
{
    public static TransactionDto From(Transaction transaction, Analysis? analysis) => new(
        transaction.Id,
        transaction.AccountId,
        transaction.ExternalTransactionId,
        transaction.Amount,
        transaction.Currency,
        transaction.MerchantId,
        transaction.MerchantCategory,
        transaction.OccurredAt,
        transaction.ReceivedAt,
        TransactionContextDto.From(transaction.Context),
        analysis is null ? null : AnalysisDto.From(analysis));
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

/// <summary>
/// Stored analysis result. Null on the transaction means "not completed": requested and still on its way,
/// failed, or never delivered.
/// </summary>
public sealed record AnalysisDto(
    Guid AnalysisId,
    Guid? BehavioralProfileId,
    bool IsAnomaly,
    double AnomalyScore,
    string ModelVersion,
    int FeatureSchemaVersion,
    bool ProfileWasStale,
    DateTimeOffset AnalyzedAt)
{
    public static AnalysisDto From(Analysis analysis) => new(
        analysis.AnalysisId,
        analysis.BehavioralProfileId,
        analysis.IsAnomaly,
        analysis.AnomalyScore,
        analysis.ModelVersion,
        analysis.FeatureSchemaVersion,
        analysis.ProfileWasStale,
        analysis.AnalyzedAt);
}
