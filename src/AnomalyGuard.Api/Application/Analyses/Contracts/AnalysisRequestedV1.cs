using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Analyses.Contracts;

/// <summary>
/// Message on topic <c>transaction.analysis-requested.v1</c> (.NET -> worker): everything the worker
/// needs to analyse one transaction, so it never reads the database or picks a profile itself.
/// </summary>
/// <remarks>
/// This record is the wire format (camelCase JSON). Its JSON form is pinned by a contract test shared
/// with the worker; renaming a property is a breaking change and needs a new topic version.
/// </remarks>
public sealed record AnalysisRequestedV1(
    Guid EventId,
    int SchemaVersion,
    Guid AnalysisId,
    Guid TenantId,
    Guid CustomerId,
    Guid AccountId,
    Guid TransactionId,
    AnalysisRequestedV1.TransactionData Transaction,
    AnalysisRequestedV1.ContextData TransactionContext,
    AnalysisRequestedV1.ProfileData? BehavioralProfile,
    bool ProfileWasStale,
    int FeatureSchemaVersion,
    string RequestedModelVersion)
{
    public const string Topic = "transaction.analysis-requested.v1";

    /// <summary>
    /// Builds the message for a stored transaction and its pinned request. Every call gets a new
    /// <see cref="EventId"/>; <see cref="AnalysisId"/> comes from the request and never changes.
    /// </summary>
    /// <param name="profile">The profile pinned in <paramref name="request"/>, or null for a cold start.</param>
    public static AnalysisRequestedV1 From(
        Guid tenantId, Guid customerId, Transaction transaction, BehavioralProfile? profile, AnalysisRequest request)
    {
        var context = transaction.Context;

        return new AnalysisRequestedV1(
            EventId: Guid.CreateVersion7(),
            SchemaVersion: 1,
            request.AnalysisId,
            tenantId,
            customerId,
            transaction.AccountId,
            transaction.Id,
            new TransactionData(
                transaction.Amount,
                transaction.Currency,
                transaction.MerchantId,
                transaction.MerchantCategory,
                transaction.OccurredAt),
            new ContextData(
                context.SchemaVersion,
                context.TransactionsLast5Minutes,
                context.TransactionsLastHour,
                context.TransactionsLast24Hours,
                context.AmountSpentTodaySameCurrency,
                context.MinutesSinceLastTransaction,
                context.IsNewMerchant,
                context.CalculatedAt),
            profile is null
                ? null
                : new ProfileData(
                    profile.Id, profile.Version, profile.MedianAmount, profile.AverageAmount, profile.AverageDailyTransactions),
            request.ProfileWasStale,
            request.FeatureSchemaVersion,
            request.ModelVersion);
    }

    public sealed record TransactionData(
        decimal Amount,
        string Currency,
        string MerchantId,
        string? MerchantCategory,
        DateTimeOffset OccurredAt);

    public sealed record ContextData(
        int SchemaVersion,
        int TransactionsLast5Minutes,
        int TransactionsLastHour,
        int TransactionsLast24Hours,
        decimal AmountSpentTodaySameCurrency,
        double? MinutesSinceLastTransaction,
        bool IsNewMerchant,
        DateTimeOffset CalculatedAt);

    /// <summary>Snapshot of the pinned profile version; null for a cold start.</summary>
    public sealed record ProfileData(
        Guid ProfileId,
        int Version,
        decimal MedianAmount,
        decimal AverageAmount,
        double AverageDailyTransactions);
}
