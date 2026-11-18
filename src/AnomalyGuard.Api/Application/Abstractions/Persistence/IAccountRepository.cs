using AnomalyGuard.Api.Domain.Accounts;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Access to accounts, always scoped to the tenant that owns them.</summary>
public interface IAccountRepository
{
    /// <summary>
    /// Locks the account for the rest of the current transaction and returns it, but only if it belongs
    /// to a customer of the given, active tenant. TenantId lives only on customers, so ownership is
    /// always resolved through Account -> Customer. Ownership and tenant status filter the rows before
    /// locking; a rejected caller must not lock the account or wait for its row lock. Both are checked
    /// again once the lock is granted, so a tenant suspended while the caller waited is rejected too.
    /// </summary>
    /// <remarks>
    /// Must be called inside <see cref="IUnitOfWork.BeginTransactionAsync"/>. Authorized callers for the same account
    /// wait for each other here, so everything they read afterwards includes the previous caller's writes.
    /// </remarks>
    Task<Account?> LockForTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken);
}
