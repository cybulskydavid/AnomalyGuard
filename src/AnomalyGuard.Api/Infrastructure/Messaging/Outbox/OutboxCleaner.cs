using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry;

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
    /// <summary>Deletes the expired messages <paramref name="batchSize"/> at a time, oldest first, until none is left.</summary>
    /// <remarks>
    /// Each batch is a statement of its own, committed on its own. However much has piled up (the first run
    /// deletes everything sent before the retention time), no statement grows with it: its locks, its WAL and
    /// its run time stay those of one batch, and the batches deleted before a failure or a shutdown stay deleted.
    /// </remarks>
    /// <returns>How many messages were deleted.</returns>
    public async Task<int> DeleteExpiredAsync(int batchSize, CancellationToken cancellationToken)
    {
        // A batch of 0 would delete nothing, over and over.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        // Housekeeping, not part of any request: not traced.
        using var untraced = SuppressInstrumentationScope.Begin();

        // Fixed for the whole run: messages published in the meantime are newer, so the loop ends.
        var cutoff = timeProvider.GetUtcNow() - options.Value.RetainPublishedFor;
        var total = 0;
        int deleted;
        do
        {
            // PostgreSQL's DELETE has no LIMIT, hence the subquery. Its condition and order are those of
            // ix_outbox_messages_published, so it reads just the batch from that index instead of scanning
            // and sorting the table.
            deleted = await dbContext.Database.ExecuteSqlAsync($"""
                DELETE FROM outbox_messages
                WHERE id IN (
                    SELECT id FROM outbox_messages
                    WHERE published_at IS NOT NULL AND published_at < {cutoff}
                    ORDER BY published_at
                    LIMIT {batchSize})
                """, cancellationToken);
            total += deleted;
        }
        while (deleted == batchSize);

        if (total > 0)
            logger.LogInformation("Deleted {Count} outbox messages published before {Cutoff:O}.", total, cutoff);
        return total;
    }
}
