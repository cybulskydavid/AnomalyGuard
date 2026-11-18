using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenTelemetry;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>
/// Deletes published outbox messages once they are older than <see cref="OutboxOptions.RetainPublishedFor"/>.
/// Unpublished messages are never deleted, however old: they still have to go out.
/// </summary>
public sealed class OutboxCleaner(
    AnomalyGuardDbContext dbContext,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxCleaner> logger)
{
    /// <returns>How many messages were deleted.</returns>
    public async Task<int> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        // Housekeeping, not part of any request: not traced.
        using var untraced = SuppressInstrumentationScope.Begin();

        var cutoff = timeProvider.GetUtcNow() - options.Value.RetainPublishedFor;
        var deleted = await dbContext.OutboxMessages
            .Where(m => m.PublishedAt != null && m.PublishedAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted > 0)
            logger.LogInformation("Deleted {Count} outbox messages published before {Cutoff:O}.", deleted, cutoff);
        return deleted;
    }
}
