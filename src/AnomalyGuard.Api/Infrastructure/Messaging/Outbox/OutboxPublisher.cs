using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Result of one round: how many messages were published, and whether a publish failed.</summary>
public sealed record OutboxRound(int Published, bool Failed);

/// <summary>Publishes unsent outbox messages, oldest first.</summary>
public sealed class OutboxPublisher(
    AnomalyGuardDbContext dbContext,
    IMessagePublisher publisher,
    TimeProvider timeProvider,
    ILogger<OutboxPublisher> logger)
{
    /// <remarks>
    /// The batch is locked with FOR UPDATE SKIP LOCKED for the rest of the round, so several API instances
    /// can run dispatchers without publishing the same message at the same time. Publishing and marking
    /// the row as sent are not atomic: if the process dies in between, the message is published again
    /// later. That duplicate is acceptable because the consumers are idempotent.
    /// </remarks>
    public async Task<OutboxRound> PublishPendingAsync(int batchSize, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        var batch = await dbContext.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE published_at IS NULL
                ORDER BY created_at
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
                await publisher.PublishAsync(message.Topic, message.Payload, cancellationToken);
                message.MarkPublished(timeProvider.GetUtcNow());
                published++;
            }
            catch (PublishException ex)
            {
                // The broker or sidecar is most likely down for every message, so the round stops here.
                // An expected failure while the sidecar is down: logged without the stack trace.
                message.RecordFailure(ex.InnerException?.Message ?? ex.Message);
                logger.LogWarning(
                    "Outbox message {MessageId} ({Topic}) not published, attempt {Attempt}: {Error}. It will be retried.",
                    message.Id, message.Topic, message.FailedAttempts, message.LastError);
                failed = true;
                break;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new OutboxRound(published, failed);
    }
}
