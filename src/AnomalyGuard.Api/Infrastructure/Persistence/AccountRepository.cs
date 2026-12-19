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

        // Apply ownership and tenant status before locking: rejected callers must neither lock the
        // account nor wait for its current writer. OF a limits row locking to the account, so unrelated
        // accounts of the same customer or tenant can still be processed concurrently.
        // NO KEY UPDATE serialises account writers without blocking inserts referencing the account.
        // Return the locked row in the same query. AsNoTracking prevents a previously loaded entity
        // from hiding the status committed by the writer we waited for.
        var account = await dbContext.Accounts
            .FromSql($"""
                SELECT a.*
                FROM accounts AS a
                JOIN customers AS c ON c.id = a.customer_id
                JOIN tenants AS t ON t.id = c.tenant_id
                WHERE a.id = {accountId}
                  AND t.id = {tenantId}
                  AND t.status = {TenantStatus.Active.ToString()}
                FOR NO KEY UPDATE OF a
                """)
            .AsNoTracking()
            .SingleOrDefaultAsync(cancellationToken);

        if (account is null)
            return null;

        // After waiting for the lock, PostgreSQL re-reads only the locked account row: the customer and
        // tenant rows above are still the ones seen when the statement started, so a tenant suspended
        // during the wait looked active. This second statement (READ COMMITTED) sees everything committed
        // before the lock was granted. A suspension committed after it is not seen, as with any check.
        var stillAuthorized = await (
            from customer in dbContext.Customers
            join tenant in dbContext.Tenants on customer.TenantId equals tenant.Id
            where customer.Id == account.CustomerId && tenant.Id == tenantId && tenant.Status == TenantStatus.Active
            select customer.Id).AnyAsync(cancellationToken);

        return stillAuthorized ? account : null;
    }

    public Task<bool> IsOwnedByTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken) => (
        from account in dbContext.Accounts
        join customer in dbContext.Customers on account.CustomerId equals customer.Id
        where account.Id == accountId && customer.TenantId == tenantId
        select account.Id).AnyAsync(cancellationToken);
}
