namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>
/// A message Dapr moved to a dead-letter topic: it failed every retry, or its consumer rejected it (DROP).
/// Technical record, not part of the domain: kept for a person to look at; nothing processes it again.
/// </summary>
public sealed class DeadLetter
{
    public const int MaxTopicLength = 200;
    public const int MaxEventIdLength = 200;

    public Guid Id { get; private set; }

    /// <summary>
    /// The topic the CloudEvent names. Dapr keeps the original topic when it moves a message to a
    /// dead-letter topic, so this is where the message failed, e.g. transaction.analyzed.v1 (measured).
    /// </summary>
    public string Topic { get; private set; } = null!;

    /// <summary>The CloudEvent's id. With the topic, what makes a redelivery the same dead letter.</summary>
    public string EventId { get; private set; } = null!;

    /// <summary>The CloudEvent exactly as delivered, also when it is not valid JSON.</summary>
    public string Body { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    private DeadLetter() { } // EF Core

    public static DeadLetter Create(string topic, string eventId, string body, DateTimeOffset receivedAt) => new()
    {
        Id = Guid.CreateVersion7(receivedAt),
        Topic = topic.Length <= MaxTopicLength ? topic : topic[..MaxTopicLength],
        EventId = eventId.Length <= MaxEventIdLength ? eventId : eventId[..MaxEventIdLength],
        Body = body,
        ReceivedAt = receivedAt.ToUniversalTime()
    };
}
