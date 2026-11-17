using AnomalyGuard.Api.Application.Transactions.GetTransaction;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Read side of transactions: returns DTOs for queries, never tracked entities.</summary>
public interface ITransactionReadStore
{
    /// <summary>Returns the transaction only if its account belongs to the given tenant.</summary>
    Task<TransactionDto?> GetForTenantAsync(Guid transactionId, Guid tenantId, CancellationToken cancellationToken);
}
