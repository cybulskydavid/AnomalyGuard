using System.Diagnostics;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Result of one round: how many messages were published, and whether a publish failed.</summary>
public sealed record OutboxRound(int Published, bool Failed);

/// <summary>Publishes unsent outbox messages whose next attempt is due, in the order of those attempts.</summary>
public sealed class OutboxPublisher(
    AnomalyGuardDbContext dbContext,
    IMessagePublisher publisher,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxPublisher> logger)
{
    /// <summary>Source of the publish spans; registered with the tracing in AddTracing.</summary>
    public const string ActivitySourceName = "AnomalyGuard.Outbox";

    private static readonly ActivitySource Source = new(ActivitySourceName);

    /// <remarks>
    /// The batch is locked with FOR UPDATE SKIP LOCKED for the rest of the round, so several API instances
    /// can run dispatchers without publishing the same message at the same time. Publishing and marking
    /// the row as sent are not atomic: if the process dies in between, the message is published again
    /// later. That duplicate is acceptable because the consumers are idempotent.
    /// </remarks>
    public async Task<OutboxRound> PublishPendingAsync(int batchSize, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = timeProvider.GetUtcNow();

        // The dispatcher polls every second. A trace of every poll would bury the real ones, so the round
        // is not traced; only the publishing of a message is (PublishTracedAsync).
        using var untraced = SuppressInstrumentationScope.Begin();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // Ordered by the next attempt rather than by age: a message that failed is pushed back, so the
        // messages behind it still go out even if it can never be published.
        var batch = await dbContext.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE published_at IS NULL AND next_attempt_at <= {now}
                ORDER BY next_attempt_at
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        var published = 0;
        var failed = false;
        foreach (var message in batch)
        {
            try
            {
                await PublishTracedAsync(message, cancellationToken);
                message.MarkPublished(timeProvider.GetUtcNow());
                published++;
            }
            catch (PublishException ex)
            {
                // Most likely the sidecar is down for every message, so the round stops here. An expected
                // failure, so it is logged without the stack trace.
                message.RecordFailure(
                    ex.InnerException?.Message ?? ex.Message, timeProvider.GetUtcNow(), settings.RetryDelay, settings.MaxRetryDelay);
                logger.LogWarning(
                    "Outbox message {MessageId} ({Topic}) not published, attempt {Attempt}: {Error}. Next attempt at {NextAttemptAt:O}.",
                    message.Id, message.Topic, message.FailedAttempts, message.LastError, message.NextAttemptAt);
                failed = true;
                break;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The app is shutting down. Not a failure of the message; it stays unsent for the next start.
                break;
            }
        }

        // Deliberately not cancellable: the messages the broker has already accepted must be marked as
        // sent even during shutdown, or they would all be published again after the restart.
        await dbContext.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        return new OutboxRound(published, failed);
    }

    /// <summary>
    /// Publishes in a span of the trace the message was written in (<see cref="OutboxMessage.TraceParent"/>).
    /// The dispatcher runs later and outside any request, so without this the trace would end at the
    /// registration, and the analysis would start a trace of its own.
    /// </summary>
    private async Task PublishTracedAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        using var traced = SuppressInstrumentationScope.Begin(false);

        var parent = ActivityContext.TryParse(message.TraceParent, null, isRemote: true, out var context) ? context : default;
        using var activity = Source.StartActivity($"publish {message.Topic}", ActivityKind.Producer, parent);
        activity?.SetTag("messaging.system", "dapr");
        activity?.SetTag("messaging.destination.name", message.Topic);
        activity?.SetTag("messaging.message.id", message.Id.ToString());
        activity?.SetTag("outbox.failed_attempts", message.FailedAttempts);

        try
        {
            await publisher.PublishAsync(message.Topic, message.Payload, cancellationToken);
        }
        catch (PublishException ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.InnerException?.Message ?? ex.Message);
            throw;
        }
    }
}
