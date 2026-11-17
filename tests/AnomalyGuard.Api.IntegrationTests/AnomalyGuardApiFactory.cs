using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Customers;
using AnomalyGuard.Api.Domain.Tenants;
using AnomalyGuard.Api.Infrastructure.Persistence;
using System.Text.Json;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Infrastructure.Messaging;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Runs the real API against a throwaway PostgreSQL container; migrations are applied at startup.
/// The outbox dispatcher is off: tests read the outbox directly or publish it with
/// <see cref="PublishOutboxAsync"/>, which sends to <see cref="Publisher"/> instead of a Dapr sidecar.
/// </summary>
public sealed class AnomalyGuardApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public RecordingMessagePublisher Publisher { get; } = new();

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
        // A failed message is retried after 0.1 s instead of 5 s, so tests can wait for the retry.
        builder.UseSetting("Outbox:RetryDelay", "00:00:00.1");
        builder.ConfigureTestServices(services => services.AddSingleton<IMessagePublisher>(Publisher));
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

    /// <summary>A fresh tenant + customer + account, so tests do not share history.</summary>
    public async Task<(Guid TenantId, Guid AccountId)> CreateTenantWithAccountAsync(bool closed = false)
    {
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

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
}
