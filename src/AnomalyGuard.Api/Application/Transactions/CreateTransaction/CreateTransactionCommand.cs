namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>
/// Transaction to register; also the JSON body of POST /transactions. Text fields are nullable because
/// a client may omit them - the domain then rejects the transaction with a message naming the field.
/// </summary>
public sealed record CreateTransactionCommand(
    Guid AccountId,
    string? ExternalTransactionId,
    decimal Amount,
    string? Currency,
    string? MerchantId,
    string? MerchantCategory,
    DateTimeOffset OccurredAt);
