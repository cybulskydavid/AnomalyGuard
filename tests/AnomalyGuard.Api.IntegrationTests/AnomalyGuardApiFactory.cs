using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Customers;
using AnomalyGuard.Api.Domain.Tenants;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Runs the real API against a throwaway PostgreSQL container; migrations are applied at startup.
/// Publishing goes to <see cref="Publisher"/> instead of a Dapr sidecar.
/// </summary>
public sealed class AnomalyGuardApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public RecordingAnalysisRequestPublisher Publisher { get; } = new();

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
        builder.ConfigureTestServices(services => services.AddSingleton<IAnalysisRequestPublisher>(Publisher));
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
