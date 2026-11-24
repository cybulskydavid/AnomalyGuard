using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Outbox dispatcher and cleanup settings; section "Outbox" of the configuration.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>
    /// Whether this instance runs the dispatcher and the cleanup. Off in the tests, which publish and
    /// clean up explicitly.
    /// </summary>
    public bool DispatcherEnabled { get; init; } = true;

    /// <summary>How often to look for unsent messages while there is nothing to do.</summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan PollingInterval { get; init; }

    /// <summary>
    /// Pause of the dispatcher after a failed publish, so a missing sidecar is not hammered; also how long
    /// a failed message waits before its first retry, and the cleanup before it tries a failed run again.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan RetryDelay { get; init; }

    /// <summary>Longest wait between retries of one message; the wait doubles after each failure up to this.</summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "01:00:00")]
    public TimeSpan MaxRetryDelay { get; init; }

    /// <summary>Messages taken (and locked) per round.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; init; }

    /// <summary>
    /// How long a published message is kept, to look up what was sent; then the cleanup deletes it. The
    /// request it carried stays in analysis_requests, so nothing needed later is lost.
    /// </summary>
    [Range(typeof(TimeSpan), "01:00:00", "365.00:00:00")]
    public TimeSpan RetainPublishedFor { get; init; }

    /// <summary>How often the cleanup runs.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan CleanupInterval { get; init; }

    /// <summary>
    /// Messages the cleanup deletes per statement: a backlog goes in several short statements rather than
    /// in one that grows with it.
    /// </summary>
    [Range(1, 100_000)]
    public int CleanupBatchSize { get; init; }
}
