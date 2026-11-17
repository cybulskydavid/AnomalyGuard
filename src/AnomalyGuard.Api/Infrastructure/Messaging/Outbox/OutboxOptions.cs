using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Outbox dispatcher settings; section "Outbox" of the configuration.</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>Whether this instance runs the dispatcher. Off in the tests, which publish explicitly.</summary>
    public bool DispatcherEnabled { get; init; } = true;

    /// <summary>How often to look for unsent messages while there is nothing to do.</summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan PollingInterval { get; init; }

    /// <summary>Pause after a failed publish, so a missing sidecar is not hammered.</summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan RetryDelay { get; init; }

    /// <summary>Messages taken (and locked) per round.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; init; }
}
