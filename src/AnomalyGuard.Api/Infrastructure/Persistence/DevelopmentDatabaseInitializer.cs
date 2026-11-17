using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Customers;
using AnomalyGuard.Api.Domain.Tenants;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>
/// Local demo only: applies migrations and inserts two tenants with fixed ids, so requests can be
/// replayed and tenant isolation can be shown. Account A has a behavioral profile and account B has
/// none, so both the profile path and the cold start can be demonstrated.
/// Not meant to run outside Development.
/// </summary>
public static class DevelopmentDatabaseInitializer
{
    public static readonly Guid TenantAId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    public static readonly Guid CustomerAId = Guid.Parse("44444444-4444-4444-8444-444444444444");
    public static readonly Guid AccountAId = Guid.Parse("55555555-5555-4555-8555-555555555555");
    public static readonly Guid ProfileAId = Guid.Parse("77777777-7777-4777-8777-777777777777");

    public static readonly Guid TenantBId = Guid.Parse("33333333-3333-4333-8333-3333333333bb");
    public static readonly Guid CustomerBId = Guid.Parse("44444444-4444-4444-8444-4444444444bb");
    public static readonly Guid AccountBId = Guid.Parse("55555555-5555-4555-8555-5555555555bb");

    private static readonly TimeSpan ProfileWindow = TimeSpan.FromDays(30);

    /// <summary>Each part is seeded only if missing, so a database seeded by an older version is topped up.</summary>
    public static async Task MigrateAndSeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AnomalyGuardDbContext>();

        await dbContext.Database.MigrateAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;

        if (!await dbContext.Tenants.AnyAsync(t => t.Id == TenantAId, cancellationToken))
        {
            dbContext.Tenants.AddRange(
                Tenant.Create(TenantAId, "Demo Bank A", now),
                Tenant.Create(TenantBId, "Demo Bank B", now));
            dbContext.Customers.AddRange(
                Customer.Create(CustomerAId, TenantAId, "customer-a-1", now),
                Customer.Create(CustomerBId, TenantBId, "customer-b-1", now));
            dbContext.Accounts.AddRange(
                Account.Create(AccountAId, CustomerAId, "account-a-1", now),
                Account.Create(AccountBId, CustomerBId, "account-b-1", now));
        }

        if (!await dbContext.BehavioralProfiles.AnyAsync(p => p.AccountId == AccountAId, cancellationToken))
        {
            // Hand-picked statistics of a "typical" account; they are not derived from stored transactions.
            dbContext.BehavioralProfiles.Add(BehavioralProfile.Create(
                ProfileAId,
                AccountAId,
                version: 1,
                medianAmount: 120m,
                averageAmount: 150m,
                averageDailyTransactions: 3.2,
                windowFrom: now - ProfileWindow,
                windowTo: now,
                calculatedAt: now));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
