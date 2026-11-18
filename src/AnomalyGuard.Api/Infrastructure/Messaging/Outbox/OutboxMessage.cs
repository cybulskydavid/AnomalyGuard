namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>
/// A message waiting to be published, stored in the same database transaction as the data it describes.
/// Technical record, not part of the domain.
/// </summary>
public sealed class OutboxMessage
{
    public const int MaxTopicLength = 200;
    public const int MaxErrorLength = 1000;

    /// <summary>Length of a W3C traceparent, version 00: "00-{trace id}-{span id}-{flags}".</summary>
    public const int MaxTraceParentLength = 55;

    public Guid Id { get; private set; }

    public string Topic { get; private set; } = null!;

    /// <summary>The message exactly as it will be published (JSON).</summary>
    public string Payload { get; private set; } = null!;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the broker accepted the message; null while it is still to be sent.</summary>
    public DateTimeOffset? PublishedAt { get; private set; }

    /// <summary>
    /// Earliest time of the next attempt: the creation time at first, pushed back after every failure.
    /// The dispatcher takes messages in this order, so one that keeps failing moves behind the others
    /// instead of blocking them.
    /// </summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>Failed attempts so far; for monitoring, nothing gives up after a number of them.</summary>
    public int FailedAttempts { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>
    /// W3C traceparent of the trace the message was written in (the registering request), or null when
    /// nothing was traced. The dispatcher publishes the message as part of that trace, so it continues
    /// across the database, where Dapr cannot carry it.
    /// </summary>
    public string? TraceParent { get; private set; }

    private OutboxMessage() { } // EF Core

    public static OutboxMessage Create(string topic, string payload, DateTimeOffset createdAt, string? traceParent = null) => new()
    {
        Id = Guid.CreateVersion7(createdAt),
        Topic = topic,
        Payload = payload,
        CreatedAt = createdAt.ToUniversalTime(),
        NextAttemptAt = createdAt.ToUniversalTime(),
        TraceParent = traceParent is { Length: <= MaxTraceParentLength } ? traceParent : null
    };

    public void MarkPublished(DateTimeOffset publishedAt) => PublishedAt = publishedAt.ToUniversalTime();

    /// <summary>
    /// Records a failed attempt and postpones the next one: <paramref name="firstDelay"/> after the first
    /// failure, doubling after each further one, but never more than <paramref name="maxDelay"/>.
    /// </summary>
    public void RecordFailure(string error, DateTimeOffset failedAt, TimeSpan firstDelay, TimeSpan maxDelay)
    {
        FailedAttempts++;
        LastError = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

        // The exponent is capped, so the multiplication cannot overflow however often the message fails.
        var backoff = firstDelay * Math.Pow(2, Math.Min(FailedAttempts - 1, 30));
        NextAttemptAt = (failedAt + (backoff < maxDelay ? backoff : maxDelay)).ToUniversalTime();
    }
}
