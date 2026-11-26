using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>
/// Outbox dispatcher settings; section "Outbox" of the configuration. The cleanup has a section of its own,
/// see <see cref="OutboxCleanupOptions"/>.
/// </summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>Whether this instance runs the dispatcher. Off in the tests, which publish explicitly.</summary>
    public bool DispatcherEnabled { get; init; } = true;

    /// <summary>How often to look for unsent messages while there is nothing to do.</summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan PollingInterval { get; init; }

    /// <summary>
    /// Pause of the dispatcher after a failed publish, so a missing sidecar is not hammered; also how long
    /// a failed message waits before its first retry.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan RetryDelay { get; init; }

    /// <summary>Longest wait between retries of one message; the wait doubles after each failure up to this.</summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "01:00:00")]
    public TimeSpan MaxRetryDelay { get; init; }

    /// <summary>Messages taken (and locked) per round.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; init; }
}
