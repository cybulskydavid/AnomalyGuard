using System.Text.Json;
using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Customers;
using AnomalyGuard.Api.Domain.Tenants;
using AnomalyGuard.Api.Infrastructure.Messaging;
using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Testcontainers.PostgreSql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Runs the real API against a throwaway PostgreSQL container; migrations are applied at startup.
/// The outbox dispatcher is off: tests read the outbox directly or publish it with
/// <see cref="PublishOutboxAsync"/>, which sends to <see cref="Publisher"/> instead of a Dapr sidecar.
/// The app's clock is <see cref="Clock"/>, not the system clock.
/// </summary>
public sealed class AnomalyGuardApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public RecordingMessagePublisher Publisher { get; } = new();

    /// <summary>Answers POST /analysis/preview instead of the worker behind Dapr Service Invocation.</summary>
    public FakeAnalysisPreviewClient PreviewClient { get; } = new();

    /// <summary>The time at which <see cref="Clock"/> starts.</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The app's clock. It starts at <see cref="Start"/> and moves 1 ms on every read, so every
    /// timestamp the app takes (e.g. ReceivedAt, taken under the account lock) is unique and ordered
    /// like the reads, whatever the machine's clock resolution or date. Tests move it on with Advance.
    /// </summary>
    public FakeTimeProvider Clock { get; } = new(Start) { AutoAdvanceAmount = TimeSpan.FromMilliseconds(1) };

    /// <summary>Connection string of the test database, for tests that act on PostgreSQL directly.</summary>
    public string ConnectionString => _postgres.GetConnectionString();

    public Task InitializeAsync() => _postgres.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:AnomalyGuard", _postgres.GetConnectionString());
        builder.UseSetting("Outbox:DispatcherEnabled", "false");
        builder.UseSetting("Outbox:Cleanup:Enabled", "false");
        builder.UseSetting("DeadLetters:CleanupEnabled", "false");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMessagePublisher>(Publisher);
            services.AddSingleton<IAnalysisPreviewClient>(PreviewClient);
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    public HttpClient CreateClientFor(Guid tenantId)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        return client;
    }

    public async Task<T> WithDbContextAsync<T>(Func<AnomalyGuardDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AnomalyGuardDbContext>());
    }

    /// <summary>The analysis request the outbox holds for <paramref name="transactionId"/>, as the worker would get it.</summary>
    public async Task<AnalysisRequestedV1> AnalysisRequestedFor(Guid transactionId)
    {
        var payloads = await WithDbContextAsync(db => db.OutboxMessages.AsNoTracking()
            .Where(m => m.Topic == AnalysisRequestedV1.Topic)
            .Select(m => m.Payload)
            .ToListAsync());

        return Assert.Single(
            payloads.Select(p => JsonSerializer.Deserialize<AnalysisRequestedV1>(p, ContractJson.Options)!),
            m => m.TransactionId == transactionId);
    }

    /// <summary>Runs one dispatcher round, as the background service would.</summary>
    public async Task<OutboxRound> PublishOutboxAsync(int batchSize = 1000, CancellationToken cancellationToken = default)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxPublisher>().PublishPendingAsync(batchSize, cancellationToken);
    }

    /// <summary>Runs the outbox cleanup once, as the background service would.</summary>
    public async Task<int> CleanUpOutboxAsync(int batchSize = 1000)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxCleaner>().DeleteExpiredAsync(batchSize, CancellationToken.None);
    }

    /// <summary>Runs the dead letter cleanup once, as the background service would.</summary>
    public async Task<int> CleanUpDeadLettersAsync(int batchSize = 1000)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DeadLetterCleaner>().DeleteExpiredAsync(batchSize, CancellationToken.None);
    }

    /// <summary>A fresh tenant + customer + account, so tests do not share history.</summary>
    public async Task<(Guid TenantId, Guid AccountId)> CreateTenantWithAccountAsync(bool closed = false)
    {
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var now = Start;

        await WithDbContextAsync(async db =>
        {
            db.Tenants.Add(Tenant.Create(tenantId, $"tenant-{tenantId:N}", now));
            db.Customers.Add(Customer.Create(customerId, tenantId, "customer-1", now));
            var account = Account.Create(accountId, customerId, "account-1", now);
            if (closed)
                account.Close();
            db.Accounts.Add(account);
            return await db.SaveChangesAsync();
        });

        return (tenantId, accountId);
    }

    /// <summary>Suspends the tenant the only way there is today: directly in the database.</summary>
    public Task SuspendTenantAsync(Guid tenantId) => SetTenantStatusAsync(tenantId, TenantStatus.Suspended);

    public Task ReactivateTenantAsync(Guid tenantId) => SetTenantStatusAsync(tenantId, TenantStatus.Active);

    private Task SetTenantStatusAsync(Guid tenantId, TenantStatus status) =>
        WithDbContextAsync(db => db.Tenants.Where(t => t.Id == tenantId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.Status, status)));
}
