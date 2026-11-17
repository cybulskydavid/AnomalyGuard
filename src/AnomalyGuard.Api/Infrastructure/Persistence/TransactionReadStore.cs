using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Transactions.GetTransaction;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>
/// Tenant-scoped transaction query: Transaction -> Account -> Customer filtered by tenant, with the
/// analysis left-joined.
/// </summary>
public sealed class TransactionReadStore(AnomalyGuardDbContext dbContext) : ITransactionReadStore
{
    public async Task<TransactionDto?> GetForTenantAsync(
        Guid transactionId, Guid tenantId, CancellationToken cancellationToken)
    {
        var query =
            from transaction in dbContext.Transactions.AsNoTracking()
            join account in dbContext.Accounts on transaction.AccountId equals account.Id
            join customer in dbContext.Customers on account.CustomerId equals customer.Id
            join analysis in dbContext.Analyses on transaction.Id equals analysis.TransactionId into analyses
            from analysis in analyses.DefaultIfEmpty()
            where transaction.Id == transactionId && customer.TenantId == tenantId
            select new { transaction, analysis };

        var found = await query.FirstOrDefaultAsync(cancellationToken);

        return found is null ? null : TransactionDto.From(found.transaction, found.analysis);
    }
}
