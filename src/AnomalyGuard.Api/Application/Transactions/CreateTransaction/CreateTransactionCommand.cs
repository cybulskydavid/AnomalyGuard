namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>Request to register a transaction on an account of the given tenant.</summary>
public sealed record CreateTransactionCommand(
    Guid TenantId,
    Guid AccountId,
    string ExternalTransactionId,
    decimal Amount,
    string Currency,
    string MerchantId,
    string? MerchantCategory,
    DateTimeOffset OccurredAt);
