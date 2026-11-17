using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The outbox dispatcher on a real PostgreSQL, publishing to a fake sidecar.</summary>
/// <remarks>Tests of one class run one after another, so they can switch the shared fake publisher.</remarks>
public sealed class OutboxTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private async Task<Guid> RegisterAsync(Guid tenantId, Guid accountId)
    {
        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", new
        {
            accountId,
            externalTransactionId = Guid.NewGuid().ToString(),
            amount = 10m,
            currency = "PLN",
            merchantId = "merchant-1",
            occurredAt = DateTimeOffset.UtcNow
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();
    }

    /// <summary>The outbox row carrying the request of <paramref name="transactionId"/>.</summary>
    private Task<(DateTimeOffset? PublishedAt, int FailedAttempts, string? LastError)> OutboxRowAsync(Guid transactionId) =>
        factory.WithDbContextAsync(async db =>
        {
            var rows = await db.OutboxMessages.AsNoTracking().ToListAsync();
            var row = Assert.Single(rows, m => m.Payload.Contains(transactionId.ToString()));
            return (row.PublishedAt, row.FailedAttempts, row.LastError);
        });

    /// <summary>Publishes whatever earlier tests left behind, so a test starts with an empty outbox.</summary>
    private async Task DrainAsync()
    {
        factory.Publisher.Failing = false;
        while ((await factory.PublishOutboxAsync()).Published > 0) { }
    }

    [Fact]
    public async Task Pending_message_is_published_once_and_marked_as_sent()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        Assert.Null((await OutboxRowAsync(transactionId)).PublishedAt);

        var round = await factory.PublishOutboxAsync();
        await factory.PublishOutboxAsync();

        Assert.Equal(new OutboxRound(1, Failed: false), round);
        Assert.Equal(1, factory.Publisher.TimesPublished(transactionId));
        Assert.NotNull((await OutboxRowAsync(transactionId)).PublishedAt);
    }

    [Fact]
    public async Task Failed_publish_keeps_the_message_for_a_later_round()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);

        factory.Publisher.Failing = true;
        try
        {
            Assert.Equal(new OutboxRound(0, Failed: true), await factory.PublishOutboxAsync());
        }
        finally
        {
            factory.Publisher.Failing = false;
        }

        var failed = await OutboxRowAsync(transactionId);
        Assert.Null(failed.PublishedAt);
        Assert.Equal(1, failed.FailedAttempts);
        Assert.Equal("Simulated sidecar outage.", failed.LastError);

        // The sidecar is back: the same message goes out, once.
        Assert.Equal(new OutboxRound(1, Failed: false), await factory.PublishOutboxAsync());
        Assert.Equal(1, factory.Publisher.TimesPublished(transactionId));
    }

    [Fact]
    public async Task Concurrent_rounds_never_publish_the_same_message_twice()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionIds = new List<Guid>();
        for (var i = 0; i < 12; i++)
            transactionIds.Add(await RegisterAsync(tenantId, accountId));

        // Slow publishes keep each round's batch locked while the other rounds look for work.
        factory.Publisher.Delay = TimeSpan.FromMilliseconds(30);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
            {
                while ((await factory.PublishOutboxAsync(batchSize: 3)).Published > 0) { }
            })));
        }
        finally
        {
            factory.Publisher.Delay = TimeSpan.Zero;
        }

        Assert.All(transactionIds, id => Assert.Equal(1, factory.Publisher.TimesPublished(id)));
    }

    [Fact]
    public async Task Background_dispatcher_publishes_new_messages_on_its_own()
    {
        await DrainAsync();
        using var withDispatcher = factory.WithWebHostBuilder(b => b
            .UseSetting("Outbox:DispatcherEnabled", "true")
            .UseSetting("Outbox:PollingInterval", "00:00:00.1"));
        withDispatcher.CreateClient(); // starts the host and its background services
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var transactionId = await RegisterAsync(tenantId, accountId);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (factory.Publisher.TimesPublished(transactionId) == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
        Assert.Equal(1, factory.Publisher.TimesPublished(transactionId));
    }
}
