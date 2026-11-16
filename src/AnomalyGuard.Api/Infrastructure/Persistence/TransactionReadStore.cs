using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Transactions.GetTransaction;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>Tenant-scoped transaction query: Transaction -> Account -> Customer filtered by tenant.</summary>
public sealed class TransactionReadStore(AnomalyGuardDbContext dbContext) : ITransactionReadStore
{
    public async Task<TransactionDto?> GetForTenantAsync(
        Guid transactionId, Guid tenantId, CancellationToken cancellationToken)
    {
        var query =
            from transaction in dbContext.Transactions.AsNoTracking()
            join account in dbContext.Accounts on transaction.AccountId equals account.Id
            join customer in dbContext.Customers on account.CustomerId equals customer.Id
            where transaction.Id == transactionId && customer.TenantId == tenantId
            select transaction;

        var found = await query.FirstOrDefaultAsync(cancellationToken);

        return found is null
            ? null
            : new TransactionDto(
                found.Id,
                found.AccountId,
                found.ExternalTransactionId,
                found.Amount,
                found.Currency,
                found.MerchantId,
                found.MerchantCategory,
                found.OccurredAt,
                found.ReceivedAt,
                TransactionContextDto.From(found.Context));
    }
}
