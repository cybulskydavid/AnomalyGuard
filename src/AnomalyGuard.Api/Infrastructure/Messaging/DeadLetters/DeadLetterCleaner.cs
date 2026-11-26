using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Deletes dead letters once they are older than <see cref="DeadLetterOptions.RetainFor"/>.</summary>
public sealed class DeadLetterCleaner(
    AnomalyGuardDbContext dbContext,
    IOptions<DeadLetterOptions> options,
    TimeProvider timeProvider,
    ILogger<DeadLetterCleaner> logger)
{
    /// <summary>Deletes the expired dead letters <paramref name="batchSize"/> at a time, oldest first (see <see cref="BatchDelete"/>).</summary>
    /// <returns>How many dead letters were deleted.</returns>
    public async Task<int> DeleteExpiredAsync(int batchSize, CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow() - options.Value.RetainFor;

        // PostgreSQL's DELETE has no LIMIT, hence the subquery; it reads just the batch from ix_dead_letters_received_at.
        var deleted = await BatchDelete.RunAsync(batchSize, batch => dbContext.Database.ExecuteSqlAsync($"""
            DELETE FROM dead_letters
            WHERE id IN (
                SELECT id FROM dead_letters
                WHERE received_at < {cutoff}
                ORDER BY received_at
                LIMIT {batch})
            """, cancellationToken));

        if (deleted > 0)
            logger.LogInformation("Deleted {Count} dead letters received before {Cutoff:O}.", deleted, cutoff);
        return deleted;
    }
}
