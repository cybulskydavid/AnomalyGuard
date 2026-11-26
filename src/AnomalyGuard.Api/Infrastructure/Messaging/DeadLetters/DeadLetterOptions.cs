using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>How long dead letters are kept and how they are cleaned up; section "DeadLetters" of the configuration.</summary>
public sealed class DeadLetterOptions
{
    public const string SectionName = "DeadLetters";

    /// <summary>Whether this instance runs the cleanup. Off in the tests, which clean up explicitly.</summary>
    public bool CleanupEnabled { get; init; } = true;

    /// <summary>How long a dead letter is kept for a person to look at; then the cleanup deletes it.</summary>
    [Range(typeof(TimeSpan), "01:00:00", "365.00:00:00")]
    public TimeSpan RetainFor { get; init; }

    /// <summary>How often the cleanup runs.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan CleanupInterval { get; init; }

    /// <summary>
    /// How long the cleanup waits before trying a failed run again; the wait doubles after every further
    /// failure, up to <see cref="CleanupInterval"/>.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:10:00")]
    public TimeSpan RetryDelay { get; init; }

    /// <summary>
    /// Dead letters the cleanup deletes per statement: a backlog goes in several short statements rather
    /// than in one that grows with it.
    /// </summary>
    [Range(1, 100_000)]
    public int CleanupBatchSize { get; init; }
}
