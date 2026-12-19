using AnomalyGuard.Api.Application.Transactions.GetTransaction;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Read side of transactions: returns DTOs for queries, never tracked entities.</summary>
public interface ITransactionReadStore
{
    /// <summary>
    /// Returns the transaction only if its account belongs to the given tenant. The tenant's status is
    /// deliberately not checked: a suspended tenant can still read its own transactions.
    /// </summary>
    Task<TransactionDto?> GetForTenantAsync(Guid transactionId, Guid tenantId, CancellationToken cancellationToken);
}
