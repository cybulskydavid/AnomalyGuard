using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>
/// Deletes published outbox messages once they are older than <see cref="OutboxCleanupOptions.RetainPublishedFor"/>.
/// Unpublished messages are never deleted, however old: they still have to go out.
/// </summary>
public sealed class OutboxCleaner(
    AnomalyGuardDbContext dbContext,
    IOptions<OutboxCleanupOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxCleaner> logger)
{
    /// <summary>Deletes the expired messages <paramref name="batchSize"/> at a time, oldest first (see <see cref="BatchDelete"/>).</summary>
    /// <returns>How many messages were deleted.</returns>
    public async Task<int> DeleteExpiredAsync(int batchSize, CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow() - options.Value.RetainPublishedFor;

        // PostgreSQL's DELETE has no LIMIT, hence the subquery. Its condition and order are those of
        // ix_outbox_messages_published, so it reads just the batch from that index instead of scanning and
        // sorting the table.
        var deleted = await BatchDelete.RunAsync(batchSize, batch => dbContext.Database.ExecuteSqlAsync($"""
            DELETE FROM outbox_messages
            WHERE id IN (
                SELECT id FROM outbox_messages
                WHERE published_at IS NOT NULL AND published_at < {cutoff}
                ORDER BY published_at
                LIMIT {batch})
            """, cancellationToken));

        if (deleted > 0)
            logger.LogInformation("Deleted {Count} outbox messages published before {Cutoff:O}.", deleted, cutoff);
        return deleted;
    }
}
