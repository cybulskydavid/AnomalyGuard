using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Tenants;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>Resolves accounts through Account -> Customer -> Tenant, so a foreign account is never returned.</summary>
public sealed class AccountRepository(AnomalyGuardDbContext dbContext) : IAccountRepository
{
    public async Task<Account?> LockForTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is null)
            throw new InvalidOperationException("An account can only be locked inside a transaction.");

        // Row lock held until the transaction ends. NO KEY UPDATE is the lock an UPDATE of the status
        // would take: it serialises writers of this account without blocking inserts of rows that merely
        // reference it. The account is read only after the lock is granted, so its status is current.
        await dbContext.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM accounts WHERE id = {accountId} FOR NO KEY UPDATE", cancellationToken);

        var query =
            from account in dbContext.Accounts.AsNoTracking()
            join customer in dbContext.Customers on account.CustomerId equals customer.Id
            join tenant in dbContext.Tenants on customer.TenantId equals tenant.Id
            where account.Id == accountId && tenant.Id == tenantId && tenant.Status == TenantStatus.Active
            select account;

        return await query.FirstOrDefaultAsync(cancellationToken);
    }
}
