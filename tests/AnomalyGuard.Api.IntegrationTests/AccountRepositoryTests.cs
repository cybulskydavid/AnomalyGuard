using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Tenants;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Row locking in <see cref="AccountRepository.LockForTenantAsync"/> against a real PostgreSQL: who takes the
/// account lock, who waits for it, and what an authorized caller reads after waiting.
/// </summary>
public sealed class AccountRepositoryTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private AnomalyGuardDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<AnomalyGuardDbContext>()
            .UseNpgsql(factory.ConnectionString).UseSnakeCaseNamingConvention().Options);

    private async Task<(Guid AccountId, Guid CallingTenantId)> RejectedAccessAsync(bool suspendedTenant)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        if (suspendedTenant)
        {
            await factory.WithDbContextAsync(db => db.Tenants.Where(t => t.Id == tenantId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.Status, TenantStatus.Suspended)));
            return (accountId, tenantId);
        }

        var (foreignTenantId, _) = await factory.CreateTenantWithAccountAsync();
        return (accountId, foreignTenantId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejected_access_does_not_lock_the_account(bool suspendedTenant)
    {
        var (accountId, callingTenantId) = await RejectedAccessAsync(suspendedTenant);
        await using var rejectedDb = CreateDbContext();
        await using var rejectedTransaction = await rejectedDb.Database.BeginTransactionAsync();

        var account = await new AccountRepository(rejectedDb)
            .LockForTenantAsync(accountId, callingTenantId, CancellationToken.None);
        Assert.Null(account);

        // Keep the rejected transaction open: returning null must not leave a row lock behind.
        await using var probeDb = CreateDbContext();
        await using var probeTransaction = await probeDb.Database.BeginTransactionAsync();
        await probeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM accounts WHERE id = {accountId} FOR NO KEY UPDATE NOWAIT");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rejected_access_does_not_wait_for_an_account_lock(bool suspendedTenant)
    {
        var (accountId, callingTenantId) = await RejectedAccessAsync(suspendedTenant);
        await using var lockedDb = CreateDbContext();
        await using var lockedTransaction = await lockedDb.Database.BeginTransactionAsync();
        await lockedDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM accounts WHERE id = {accountId} FOR NO KEY UPDATE");

        await using var rejectedDb = CreateDbContext();
        await using var rejectedTransaction = await rejectedDb.Database.BeginTransactionAsync();
        // A server-side lock timeout detects waiting without a sleep or a wall-clock assertion.
        await rejectedDb.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '500ms'");
        var account = await new AccountRepository(rejectedDb)
            .LockForTenantAsync(accountId, callingTenantId, CancellationToken.None);

        Assert.Null(account);
    }

    [Fact]
    public async Task Waiting_for_the_lock_returns_the_committed_status_instead_of_a_tracked_copy()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        await using var readerDb = CreateDbContext();
        await readerDb.Database.OpenConnectionAsync();
        var trackedAccount = await readerDb.Accounts.SingleAsync(a => a.Id == accountId);
        Assert.Equal(AccountStatus.Active, trackedAccount.Status);

        await using var writerDb = CreateDbContext();
        await using var writerTransaction = await writerDb.Database.BeginTransactionAsync();
        var accountToClose = await writerDb.Accounts.SingleAsync(a => a.Id == accountId);
        accountToClose.Close();
        await writerDb.SaveChangesAsync();

        await using var readerTransaction = await readerDb.Database.BeginTransactionAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var readTask = new AccountRepository(readerDb)
            .LockForTenantAsync(accountId, tenantId, deadline.Token);

        // Observe a real lock wait before committing; starting a task alone does not prove that its
        // SELECT reached PostgreSQL while the account still had an uncommitted status change.
        await WaitUntilBlockedAsync(readerDb, writerDb, deadline.Token);

        await writerTransaction.CommitAsync(deadline.Token);
        var lockedAccount = await readTask;

        Assert.NotNull(lockedAccount);
        Assert.Equal(AccountStatus.Closed, lockedAccount.Status);
        Assert.NotSame(trackedAccount, lockedAccount);
        Assert.Equal(AccountStatus.Active, trackedAccount.Status);
    }

    [Fact]
    public async Task Tenant_suspended_while_waiting_for_the_lock_is_rejected_after_the_wait()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        await using var writerDb = CreateDbContext();
        await using var writerTransaction = await writerDb.Database.BeginTransactionAsync();
        await writerDb.Database.ExecuteSqlAsync($"SELECT 1 FROM accounts WHERE id = {accountId} FOR NO KEY UPDATE");

        await using var readerDb = CreateDbContext();
        await using var readerTransaction = await readerDb.Database.BeginTransactionAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var readTask = new AccountRepository(readerDb).LockForTenantAsync(accountId, tenantId, deadline.Token);
        await WaitUntilBlockedAsync(readerDb, writerDb, deadline.Token);

        // The suspension does not touch the account row, so it commits while the reader is still waiting.
        await factory.WithDbContextAsync(db => db.Tenants.Where(t => t.Id == tenantId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.Status, TenantStatus.Suspended)));
        await writerTransaction.CommitAsync(deadline.Token);

        Assert.Null(await readTask);
    }

    /// <summary>Returns once PostgreSQL reports that <paramref name="waiting"/> waits for a lock of <paramref name="holder"/>.</summary>
    private async Task WaitUntilBlockedAsync(DbContext waiting, DbContext holder, CancellationToken cancellationToken)
    {
        await using var observer = new NpgsqlConnection(factory.ConnectionString);
        await observer.OpenAsync(cancellationToken);
        await using var blocked = new NpgsqlCommand("SELECT @holder = ANY(pg_blocking_pids(@waiting))", observer);
        blocked.Parameters.AddWithValue("holder", ((NpgsqlConnection)holder.Database.GetDbConnection()).ProcessID);
        blocked.Parameters.AddWithValue("waiting", ((NpgsqlConnection)waiting.Database.GetDbConnection()).ProcessID);
        while (await blocked.ExecuteScalarAsync(cancellationToken) is not true)
            await Task.Delay(10, cancellationToken);
    }

    [Fact]
    public async Task Authorized_access_locks_only_the_account()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        await using var lockedDb = CreateDbContext();
        await using var lockedTransaction = await lockedDb.Database.BeginTransactionAsync();
        var account = await new AccountRepository(lockedDb)
            .LockForTenantAsync(accountId, tenantId, CancellationToken.None);
        Assert.NotNull(account);
        Assert.Equal(accountId, account.Id);

        await using var probeDb = CreateDbContext();
        await using var probeTransaction = await probeDb.Database.BeginTransactionAsync();
        // Joining the parent rows must not serialize all accounts of a customer or tenant.
        await probeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM customers WHERE id = {account.CustomerId} FOR NO KEY UPDATE NOWAIT");
        await probeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM tenants WHERE id = {tenantId} FOR NO KEY UPDATE NOWAIT");
        var error = await Assert.ThrowsAsync<PostgresException>(() => probeDb.Database.ExecuteSqlAsync(
            $"SELECT 1 FROM accounts WHERE id = {accountId} FOR NO KEY UPDATE NOWAIT"));
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, error.SqlState);
    }
}
