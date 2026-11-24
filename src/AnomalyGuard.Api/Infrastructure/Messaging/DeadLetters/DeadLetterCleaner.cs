using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Deletes dead letters once they are older than <see cref="DeadLetterOptions.RetainFor"/>.</summary>
public sealed class DeadLetterCleaner(
    AnomalyGuardDbContext dbContext,
    IOptions<DeadLetterOptions> options,
    TimeProvider timeProvider,
    ILogger<DeadLetterCleaner> logger)
{
    /// <summary>Deletes the expired dead letters <paramref name="batchSize"/> at a time, oldest first, until none is left.</summary>
    /// <remarks>
    /// In batches like <see cref="Outbox.OutboxCleaner"/>: each batch is a statement of its own, committed on
    /// its own, so no statement grows with the number of dead letters to delete, and the batches deleted
    /// before a failure or a shutdown stay deleted.
    /// </remarks>
    /// <returns>How many dead letters were deleted.</returns>
    public async Task<int> DeleteExpiredAsync(int batchSize, CancellationToken cancellationToken)
    {
        // A batch of 0 would delete nothing, over and over.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);

        // Housekeeping, not part of any request: not traced.
        using var untraced = SuppressInstrumentationScope.Begin();

        // Fixed for the whole run: dead letters received in the meantime are newer, so the loop ends.
        var cutoff = timeProvider.GetUtcNow() - options.Value.RetainFor;
        var total = 0;
        int deleted;
        do
        {
            // PostgreSQL's DELETE has no LIMIT, hence the subquery. Its condition and order are those of
            // ix_dead_letters_received_at, so it reads just the batch from that index.
            deleted = await dbContext.Database.ExecuteSqlAsync($"""
                DELETE FROM dead_letters
                WHERE id IN (
                    SELECT id FROM dead_letters
                    WHERE received_at < {cutoff}
                    ORDER BY received_at
                    LIMIT {batchSize})
                """, cancellationToken);
            total += deleted;
        }
        while (deleted == batchSize);

        if (total > 0)
            logger.LogInformation("Deleted {Count} dead letters received before {Cutoff:O}.", total, cutoff);
        return total;
    }
}
