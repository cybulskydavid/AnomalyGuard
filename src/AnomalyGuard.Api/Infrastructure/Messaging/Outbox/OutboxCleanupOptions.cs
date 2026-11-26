using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Cleanup of the published outbox messages; section "Outbox:Cleanup" of the configuration.</summary>
public sealed class OutboxCleanupOptions
{
    public const string SectionName = "Outbox:Cleanup";

    /// <summary>Whether this instance runs the cleanup. Off in the tests, which clean up explicitly.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>
    /// How long a published message is kept, to look up what was sent; then the cleanup deletes it. The
    /// request it carried stays in analysis_requests, so nothing needed later is lost.
    /// </summary>
    [Range(typeof(TimeSpan), "01:00:00", "365.00:00:00")]
    public TimeSpan RetainPublishedFor { get; init; }

    /// <summary>How often the cleanup runs.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan Interval { get; init; }

    /// <summary>
    /// How long the cleanup waits before trying a failed run again; the wait doubles after every further
    /// failure, up to <see cref="Interval"/>.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan RetryDelay { get; init; }

    /// <summary>
    /// Messages deleted per statement: a backlog goes in several short statements rather than in one that
    /// grows with it.
    /// </summary>
    [Range(1, 100_000)]
    public int BatchSize { get; init; }
}
