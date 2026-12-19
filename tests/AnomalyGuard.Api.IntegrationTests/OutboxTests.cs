using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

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
            occurredAt = AnomalyGuardApiFactory.Start
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();
    }

    /// <summary>The outbox row carrying the request of <paramref name="transactionId"/>.</summary>
    private Task<OutboxMessage> OutboxRowAsync(Guid transactionId) =>
        factory.WithDbContextAsync(async db =>
        {
            var rows = await db.OutboxMessages.AsNoTracking().ToListAsync();
            return Assert.Single(rows, m => m.Payload.Contains(transactionId.ToString()));
        });

    /// <summary>Publishes whatever earlier tests left behind, so a test starts with an empty outbox.</summary>
    private async Task DrainAsync()
    {
        factory.Publisher.Failing = false;
        factory.Publisher.Rejected.Clear();
        factory.Publisher.AfterPublish = null;
        while (await factory.WithDbContextAsync(db => db.OutboxMessages.AnyAsync(m => m.PublishedAt == null)))
        {
            // A message failed by an earlier test is due again only after its retry delay.
            factory.Clock.Advance(TimeSpan.FromMinutes(1));
            await factory.PublishOutboxAsync();
        }
    }

    [Fact]
    public async Task Publishing_continues_the_trace_of_the_request_that_wrote_the_message()
    {
        await DrainAsync();
        // Stands in for the OpenTelemetry SDK of the running app: with a listener, activities are created.
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Microsoft.AspNetCore" or OutboxPublisher.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var traceId = ActivityTraceId.CreateRandom();
        var callerSpanId = ActivitySpanId.CreateRandom();
        var client = factory.CreateClientFor(tenantId);
        client.DefaultRequestHeaders.Add("traceparent", $"00-{traceId}-{callerSpanId}-01");

        var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId,
            externalTransactionId = Guid.NewGuid().ToString(),
            amount = 10m,
            currency = "PLN",
            merchantId = "merchant-1",
            occurredAt = AnomalyGuardApiFactory.Start
        });
        var transactionId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();
        var stored = ActivityContext.Parse((await OutboxRowAsync(transactionId)).TraceParent!, null);
        Assert.Equal(traceId, stored.TraceId);
        Assert.NotEqual(callerSpanId, stored.SpanId); // the registering request's own span, not its caller's

        // The dispatcher runs outside the request; the trace has to come from the row.
        Activity? publishing = null;
        factory.Publisher.AfterPublish = _ => publishing = Activity.Current;
        await factory.PublishOutboxAsync();

        Assert.NotNull(publishing);
        Assert.Equal(traceId, publishing.TraceId);
        Assert.Equal(stored.SpanId, publishing.ParentSpanId); // a child of the registering request, not just linked
        Assert.Equal(ActivityKind.Producer, publishing.Kind);
        Assert.Equal($"publish {AnalysisRequestedV1.Topic}", publishing.DisplayName);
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

        // The sidecar is back, but the retry is not due yet: nothing goes out before its time.
        Assert.Equal(new OutboxRound(0, Failed: false), await factory.PublishOutboxAsync());

        // Once the first retry delay (5 s) has passed, the same message goes out, once.
        factory.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(new OutboxRound(1, Failed: false), await factory.PublishOutboxAsync());
        Assert.Equal(1, factory.Publisher.TimesPublished(transactionId));
    }

    [Fact]
    public async Task Message_that_keeps_failing_does_not_block_the_ones_behind_it()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var refused = await RegisterAsync(tenantId, accountId);
        var behind = await RegisterAsync(tenantId, accountId);
        factory.Publisher.Rejected[refused] = true;

        try
        {
            // The refused message is the oldest, so it comes first and stops the first round.
            Assert.Equal(new OutboxRound(0, Failed: true), await factory.PublishOutboxAsync());
            // It is pushed back, so the next round sends the message behind it.
            Assert.Equal(new OutboxRound(1, Failed: false), await factory.PublishOutboxAsync());
            // Once its retry is due it is tried again, and still refused, without holding anything up.
            factory.Clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(new OutboxRound(0, Failed: true), await factory.PublishOutboxAsync());
        }
        finally
        {
            factory.Publisher.Rejected.Clear();
        }

        Assert.Equal(1, factory.Publisher.TimesPublished(behind));
        Assert.Equal(0, factory.Publisher.TimesPublished(refused));
        Assert.Equal(2, (await OutboxRowAsync(refused)).FailedAttempts);
    }

    [Fact]
    public async Task Retried_message_goes_behind_the_ones_that_were_due_before_it()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var refused = await RegisterAsync(tenantId, accountId);
        factory.Publisher.Rejected[refused] = true;

        try
        {
            Assert.Equal(new OutboxRound(0, Failed: true), await factory.PublishOutboxAsync());
            // Younger than the refused message, but due before its retry.
            var younger = await RegisterAsync(tenantId, accountId);
            factory.Clock.Advance(TimeSpan.FromSeconds(5));

            // Both are due now. By age the refused one would come first and stop the round before the other.
            Assert.Equal(new OutboxRound(1, Failed: true), await factory.PublishOutboxAsync());
            Assert.Equal(1, factory.Publisher.TimesPublished(younger));
        }
        finally
        {
            factory.Publisher.Rejected.Clear();
        }
    }

    [Fact]
    public async Task Shutdown_during_a_round_keeps_the_messages_already_sent_marked_as_sent()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionIds = new List<Guid>();
        for (var i = 0; i < 3; i++)
            transactionIds.Add(await RegisterAsync(tenantId, accountId));

        // The host stops right after the second message was accepted by the broker.
        using var shutdown = new CancellationTokenSource();
        var sent = 0;
        factory.Publisher.AfterPublish = _ =>
        {
            if (++sent == 2)
                shutdown.Cancel();
        };
        try
        {
            var round = await factory.PublishOutboxAsync(cancellationToken: shutdown.Token);
            Assert.Equal(new OutboxRound(2, Failed: false), round);
        }
        finally
        {
            factory.Publisher.AfterPublish = null;
        }

        var rows = await Task.WhenAll(transactionIds.Select(OutboxRowAsync));
        Assert.NotNull(rows[0].PublishedAt);
        Assert.NotNull(rows[1].PublishedAt);
        // The third was cancelled, not failed: still unsent, no failed attempt, sent once after the restart.
        Assert.Null(rows[2].PublishedAt);
        Assert.Equal(0, rows[2].FailedAttempts);

        await factory.PublishOutboxAsync();
        Assert.All(transactionIds, id => Assert.Equal(1, factory.Publisher.TimesPublished(id)));
    }

    [Fact]
    public void Retry_delay_doubles_after_each_failure_up_to_the_limit()
    {
        var start = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
        var message = OutboxMessage.Create("topic", "{}", start);

        var delays = Enumerable.Range(0, 6).Select(_ =>
        {
            message.RecordFailure("down", start, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60));
            return message.NextAttemptAt - start;
        }).ToList();

        Assert.Equal(new[] { 5, 10, 20, 40, 60, 60 }.Select(s => TimeSpan.FromSeconds(s)), delays);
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

    /// <summary>The pause a test expects of the dispatcher: short, but far longer than going on at once takes.</summary>
    private static readonly TimeSpan ExpectedPause = TimeSpan.FromMilliseconds(500);

    /// <summary>For the pauses a test does not expect: a dispatcher taking one of these never gets to its next round.</summary>
    private static readonly TimeSpan WrongPause = TimeSpan.FromHours(1);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>Gives the dispatcher its scopes, one per round, and measures the pause between the first two rounds.</summary>
    private sealed class RoundObserver(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        private readonly TaskCompletionSource<long> _firstRoundEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<TimeSpan> _firstPause = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstRoundEnded => _firstRoundEnded.Task;

        /// <summary>The time from the end of the first round to the start of the second.</summary>
        public Task<TimeSpan> FirstPause => _firstPause.Task;

        public IServiceScope CreateScope()
        {
            if (_firstRoundEnded.Task.IsCompleted)
                _firstPause.TrySetResult(Stopwatch.GetElapsedTime(_firstRoundEnded.Task.Result));
            return new Round(inner.CreateScope(), this);
        }

        private sealed class Round(IServiceScope scope, RoundObserver observer) : IServiceScope
        {
            public IServiceProvider ServiceProvider => scope.ServiceProvider;

            public void Dispose()
            {
                scope.Dispose();
                observer._firstRoundEnded.TrySetResult(Stopwatch.GetTimestamp());
            }
        }
    }

    private RoundObserver ObserveRounds() => new(factory.Services.GetRequiredService<IServiceScopeFactory>());

    private static OutboxDispatcher CreateDispatcher(
        IServiceScopeFactory scopeFactory, TimeSpan pollingInterval, TimeSpan retryDelay, int batchSize = 20) =>
        new(scopeFactory,
            Options.Create(new OutboxOptions { PollingInterval = pollingInterval, RetryDelay = retryDelay, BatchSize = batchSize }),
            NullLogger<OutboxDispatcher>.Instance);

    /// <summary>
    /// Only a lower limit, so a slow machine cannot break it, and half the pause, so the timer's resolution
    /// cannot either. A dispatcher that does not pause at all starts its next round in under a millisecond.
    /// </summary>
    private static void AssertPaused(TimeSpan pause) => Assert.True(pause >= ExpectedPause / 2, $"The dispatcher paused for only {pause}.");

    [Fact]
    public async Task Dispatcher_pauses_for_the_polling_interval_when_there_is_nothing_to_send()
    {
        await DrainAsync();
        var rounds = ObserveRounds();
        using var dispatcher = CreateDispatcher(rounds, pollingInterval: ExpectedPause, retryDelay: WrongPause);

        await dispatcher.StartAsync(CancellationToken.None);
        var pause = await rounds.FirstPause.WaitAsync(Timeout);
        await dispatcher.StopAsync(CancellationToken.None);

        AssertPaused(pause);
    }

    [Fact]
    public async Task Dispatcher_pauses_for_the_retry_delay_after_a_failed_publish()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var rounds = ObserveRounds();
        using var dispatcher = CreateDispatcher(rounds, pollingInterval: WrongPause, retryDelay: ExpectedPause);

        factory.Publisher.Failing = true;
        try
        {
            await dispatcher.StartAsync(CancellationToken.None);
            AssertPaused(await rounds.FirstPause.WaitAsync(Timeout));
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
            factory.Publisher.Failing = false;
        }

        Assert.Equal(1, (await OutboxRowAsync(transactionId)).FailedAttempts); // the first round did fail
    }

    [Fact]
    public async Task Dispatcher_survives_a_database_error_and_tries_again_after_the_retry_delay()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Publisher.AfterPublish = _ => published.TrySetResult();
        var rounds = ObserveRounds();
        using var dispatcher = CreateDispatcher(rounds, pollingInterval: WrongPause, retryDelay: ExpectedPause);

        // Without its table every round fails with a PostgresException.
        await factory.WithDbContextAsync(db => db.Database.ExecuteSqlAsync($"ALTER TABLE outbox_messages RENAME TO outbox_messages_away"));
        try
        {
            await dispatcher.StartAsync(CancellationToken.None);
            await rounds.FirstRoundEnded.WaitAsync(Timeout);
        }
        finally
        {
            await factory.WithDbContextAsync(db => db.Database.ExecuteSqlAsync($"ALTER TABLE outbox_messages_away RENAME TO outbox_messages"));
        }

        try
        {
            AssertPaused(await rounds.FirstPause.WaitAsync(Timeout));
            await published.Task.WaitAsync(Timeout); // the database is back, and so is the dispatcher
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
            factory.Publisher.AfterPublish = null;
        }

        Assert.Equal(1, factory.Publisher.TimesPublished(transactionId));
    }

    [Fact]
    public async Task Dispatcher_sends_a_backlog_batch_after_batch_without_pausing()
    {
        await DrainAsync();
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        for (var i = 0; i < 3; i++)
            await RegisterAsync(tenantId, accountId);
        var allPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = 0;
        factory.Publisher.AfterPublish = _ =>
        {
            if (++sent == 3)
                allPublished.TrySetResult();
        };
        // Any pause after a full batch lasts an hour, so the backlog only goes out in time without one.
        using var dispatcher = CreateDispatcher(ObserveRounds(), pollingInterval: WrongPause, retryDelay: WrongPause, batchSize: 1);

        try
        {
            await dispatcher.StartAsync(CancellationToken.None);
            await allPublished.Task.WaitAsync(Timeout);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
            factory.Publisher.AfterPublish = null;
        }
    }
}
