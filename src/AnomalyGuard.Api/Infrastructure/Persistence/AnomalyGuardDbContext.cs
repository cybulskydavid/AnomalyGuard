using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Customers;
using AnomalyGuard.Api.Domain.Tenants;
using AnomalyGuard.Api.Domain.Transactions;
using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>EF Core model of the OLTP schema; mappings live in the Configurations folder.</summary>
public sealed class AnomalyGuardDbContext(DbContextOptions<AnomalyGuardDbContext> options) : DbContext(options)
{
    public DbSet<Transaction> Transactions => Set<Transaction>();

    public DbSet<AnalysisRequest> AnalysisRequests => Set<AnalysisRequest>();

    public DbSet<Analysis> Analyses => Set<Analysis>();

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<BehavioralProfile> BehavioralProfiles => Set<BehavioralProfile>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<Tenant> Tenants => Set<Tenant>();

    /// <summary>Technical table of the transactional outbox; not part of the domain.</summary>
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<DeadLetter> DeadLetters => Set<DeadLetter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AnomalyGuardDbContext).Assembly);
    }
}
