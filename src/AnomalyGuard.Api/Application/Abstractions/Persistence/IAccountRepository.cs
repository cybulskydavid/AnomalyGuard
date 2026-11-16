using AnomalyGuard.Api.Domain.Accounts;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Access to accounts, always scoped to the tenant that owns them.</summary>
public interface IAccountRepository
{
    /// <summary>
    /// Returns the account only if it belongs to a customer of the given, active tenant.
    /// TenantId lives only on customers, so ownership is always resolved through Account -> Customer.
    /// </summary>
    Task<Account?> GetForTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken);
}
