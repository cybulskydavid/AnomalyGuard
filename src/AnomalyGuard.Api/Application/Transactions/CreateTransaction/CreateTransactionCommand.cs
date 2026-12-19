namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>
/// Transaction to register; also the JSON body of POST /transactions. Text fields are nullable because
/// a client may omit them - the domain then rejects the transaction with a message naming the field.
/// Only the merchant category is optional, and only it has a default: OpenAPI lists the others as required.
/// </summary>
public sealed record CreateTransactionCommand(
    Guid AccountId,
    string? ExternalTransactionId,
    decimal Amount,
    string? Currency,
    string? MerchantId,
    DateTimeOffset OccurredAt,
    string? MerchantCategory = null);
