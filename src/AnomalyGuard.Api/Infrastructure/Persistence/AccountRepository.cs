using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Tenants;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>Resolves accounts through Account -> Customer -> Tenant, so a foreign account is never returned.</summary>
public sealed class AccountRepository(AnomalyGuardDbContext dbContext) : IAccountRepository
{
    public Task<Account?> GetForTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken)
    {
        var query =
            from account in dbContext.Accounts.AsNoTracking()
            join customer in dbContext.Customers on account.CustomerId equals customer.Id
            join tenant in dbContext.Tenants on customer.TenantId equals tenant.Id
            where account.Id == accountId && tenant.Id == tenantId && tenant.Status == TenantStatus.Active
            select account;

        return query.FirstOrDefaultAsync(cancellationToken);
    }
}
