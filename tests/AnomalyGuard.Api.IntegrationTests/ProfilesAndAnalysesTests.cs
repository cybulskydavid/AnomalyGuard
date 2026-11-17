using System.Net.Http.Json;
using System.Text.Json;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Domain rules and database constraints of BehavioralProfile and Analysis on a real PostgreSQL.</summary>
public sealed class ProfilesAndAnalysesTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan FreshnessLimit = TimeSpan.FromDays(30);

    private static BehavioralProfile Profile(Guid accountId, int version) => BehavioralProfile.Create(
        Guid.NewGuid(), accountId, version, 120m, 150m, 3.2, Now.AddDays(-30), Now, Now);

    private static Analysis AnalysisOf(AnalysisRequest request) =>
        Analysis.Create(request, isAnomaly: true, anomalyScore: 0.87, analyzedAt: Now);

    /// <summary>Registers a transaction through the API, which also stores its pinned analysis request.</summary>
    private async Task<AnalysisRequest> RegisterTransactionAsync(Guid tenantId, Guid accountId)
    {
        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", new
        {
            accountId,
            externalTransactionId = Guid.NewGuid().ToString(),
            amount = 100m,
            currency = "PLN",
            merchantId = "merchant-1",
            occurredAt = Now
        });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();

        return await factory.WithDbContextAsync(db => db.AnalysisRequests.AsNoTracking().SingleAsync(r => r.TransactionId == id));
    }

    private Task<Transaction> LoadTransactionAsync(Guid transactionId) =>
        factory.WithDbContextAsync(db => db.Transactions.AsNoTracking().SingleAsync(t => t.Id == transactionId));

    private Task<int> SaveAsync(params object[] entities) => factory.WithDbContextAsync(db =>
    {
        db.AddRange(entities);
        return db.SaveChangesAsync();
    });

    private static async Task AssertUniqueViolationAsync(Func<Task> action, string constraintName)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(action);
        var postgres = Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, postgres.SqlState);
        Assert.Equal(constraintName, postgres.ConstraintName);
    }

    [Fact]
    public async Task Demo_data_has_a_current_profile_for_account_a_and_none_for_account_b()
    {
        var profiles = await factory.WithDbContextAsync(db => db.BehavioralProfiles.AsNoTracking()
            .Where(p => p.AccountId == DevelopmentDatabaseInitializer.AccountAId
                || p.AccountId == DevelopmentDatabaseInitializer.AccountBId)
            .ToListAsync());

        var profile = Assert.Single(profiles);
        Assert.Equal(DevelopmentDatabaseInitializer.ProfileAId, profile.Id);
        Assert.Equal(DevelopmentDatabaseInitializer.AccountAId, profile.AccountId);
        Assert.True(profile.IsCurrent);
    }

    [Fact]
    public async Task Seeding_twice_does_not_duplicate_demo_data()
    {
        await DevelopmentDatabaseInitializer.MigrateAndSeedAsync(factory.Services);

        var count = await factory.WithDbContextAsync(db => db.BehavioralProfiles
            .CountAsync(p => p.AccountId == DevelopmentDatabaseInitializer.AccountAId));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Analysis_with_profile_round_trips()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var profile = Profile(accountId, version: 1);
        await SaveAsync(profile);
        var request = await RegisterTransactionAsync(tenantId, accountId);
        var analysis = AnalysisOf(request);

        await SaveAsync(analysis);

        var loaded = await factory.WithDbContextAsync(db =>
            db.Analyses.AsNoTracking().SingleAsync(a => a.TransactionId == request.TransactionId));
        Assert.Equal(request.AnalysisId, loaded.AnalysisId);
        Assert.Equal(profile.Id, loaded.BehavioralProfileId);
        Assert.True(loaded.IsAnomaly);
        Assert.Equal(0.87, loaded.AnomalyScore);
        Assert.Equal("rules-v0", loaded.ModelVersion);
        Assert.Equal(Now, loaded.AnalyzedAt);
    }

    [Fact]
    public async Task Cold_start_analysis_is_stored_without_profile()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var request = await RegisterTransactionAsync(tenantId, accountId);

        await SaveAsync(AnalysisOf(request));

        var loaded = await factory.WithDbContextAsync(db =>
            db.Analyses.AsNoTracking().SingleAsync(a => a.TransactionId == request.TransactionId));
        Assert.Null(loaded.BehavioralProfileId);
    }

    [Fact]
    public async Task Second_analysis_of_the_same_transaction_is_rejected_by_the_database()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var request = await RegisterTransactionAsync(tenantId, accountId);
        await SaveAsync(AnalysisOf(request));

        await AssertUniqueViolationAsync(() => SaveAsync(AnalysisOf(request)), "pk_analyses");

        Assert.Equal(1, await factory.WithDbContextAsync(db => db.Analyses.CountAsync(a => a.TransactionId == request.TransactionId)));
    }

    [Theory]
    [InlineData("analysis_requests", "ix_analysis_requests_analysis_id")]
    [InlineData("analyses", "ix_analyses_analysis_id")]
    public async Task Analysis_id_is_unique_in_the_database(string table, string constraintName)
    {
        // The domain cannot produce two rows with one analysis id, so the constraint is checked with SQL.
        // A result is looked up by this id; a duplicate would make that lookup ambiguous.
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var first = await RegisterTransactionAsync(tenantId, accountId);
        var second = await RegisterTransactionAsync(tenantId, accountId);
        await SaveAsync(AnalysisOf(first), AnalysisOf(second));

        var exception = await Assert.ThrowsAsync<PostgresException>(() => factory.WithDbContextAsync(db => table switch
        {
            "analysis_requests" => db.Database.ExecuteSqlAsync(
                $"UPDATE analysis_requests SET analysis_id = {first.AnalysisId} WHERE transaction_id = {second.TransactionId}"),
            _ => db.Database.ExecuteSqlAsync(
                $"UPDATE analyses SET analysis_id = {first.AnalysisId} WHERE transaction_id = {second.TransactionId}")
        }));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, exception.SqlState);
        Assert.Equal(constraintName, exception.ConstraintName);
    }

    [Fact]
    public async Task Request_with_profile_of_another_account_is_rejected_by_the_domain()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var (_, otherAccountId) = await factory.CreateTenantWithAccountAsync();
        var transaction = await LoadTransactionAsync((await RegisterTransactionAsync(tenantId, accountId)).TransactionId);

        Assert.Throws<DomainException>(() =>
            AnalysisRequest.Create(transaction, Profile(otherAccountId, version: 1), "rules-v0", 1, FreshnessLimit, Now));
    }

    [Theory]
    [InlineData(30, false)]
    [InlineData(31, true)]
    public async Task Profile_older_than_the_freshness_limit_is_still_pinned_but_marked_stale(int ageInDays, bool stale)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transaction = await LoadTransactionAsync((await RegisterTransactionAsync(tenantId, accountId)).TransactionId);
        var calculatedAt = Now.AddDays(-ageInDays);
        var profile = BehavioralProfile.Create(
            Guid.NewGuid(), accountId, 1, 120m, 150m, 3.2, calculatedAt.AddDays(-30), calculatedAt, calculatedAt);

        var request = AnalysisRequest.Create(transaction, profile, "rules-v0", 1, FreshnessLimit, Now);

        Assert.Equal(profile.Id, request.BehavioralProfileId);
        Assert.Equal(stale, request.ProfileWasStale);
    }

    [Fact]
    public async Task Account_can_have_only_one_current_profile()
    {
        var (_, accountId) = await factory.CreateTenantWithAccountAsync();
        await SaveAsync(Profile(accountId, version: 1));

        await AssertUniqueViolationAsync(
            () => SaveAsync(Profile(accountId, version: 2)), "ux_behavioral_profiles_account_id_current");
    }

    [Fact]
    public async Task New_version_can_take_over_after_the_previous_one_is_retired()
    {
        var (_, accountId) = await factory.CreateTenantWithAccountAsync();
        var first = Profile(accountId, version: 1);
        await SaveAsync(first);

        await factory.WithDbContextAsync(async db =>
        {
            var current = await db.BehavioralProfiles.SingleAsync(p => p.AccountId == accountId && p.IsCurrent);
            current.Retire();
            db.BehavioralProfiles.Add(Profile(accountId, version: 2));
            return await db.SaveChangesAsync();
        });

        var versions = await factory.WithDbContextAsync(db => db.BehavioralProfiles.AsNoTracking()
            .Where(p => p.AccountId == accountId).OrderBy(p => p.Version).ToListAsync());
        Assert.Equal([false, true], versions.Select(p => p.IsCurrent));
        Assert.Equal(first.MedianAmount, versions[0].MedianAmount);
    }

    [Fact]
    public async Task Profile_version_is_unique_per_account()
    {
        var (_, accountId) = await factory.CreateTenantWithAccountAsync();
        var first = Profile(accountId, version: 1);
        first.Retire();
        await SaveAsync(first);

        await AssertUniqueViolationAsync(
            () => SaveAsync(Profile(accountId, version: 1)), "ix_behavioral_profiles_account_id_version");
    }

    [Theory]
    [InlineData(0, 10, 10, 1.0)]
    [InlineData(1, -1, 10, 1.0)]
    [InlineData(1, 10, -1, 1.0)]
    [InlineData(1, 10, 10, -0.5)]
    [InlineData(1, 10, 10, double.NaN)]
    public void Profile_with_out_of_range_values_is_rejected(int version, decimal median, decimal average, double daily)
    {
        Assert.Throws<DomainException>(() => BehavioralProfile.Create(
            Guid.NewGuid(), Guid.NewGuid(), version, median, average, daily, Now.AddDays(-30), Now, Now));
    }

    [Fact]
    public void Profile_with_empty_window_is_rejected()
    {
        Assert.Throws<DomainException>(() => BehavioralProfile.Create(
            Guid.NewGuid(), Guid.NewGuid(), 1, 10m, 10m, 1.0, Now, Now, Now));
    }
}
