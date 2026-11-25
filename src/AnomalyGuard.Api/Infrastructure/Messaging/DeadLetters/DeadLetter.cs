using System.Security.Cryptography;
using System.Text;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>
/// A message Dapr moved to a dead-letter topic: it failed every retry, or its consumer rejected it (DROP).
/// Technical record, not part of the domain: kept for a person to look at; nothing processes it again.
/// </summary>
public sealed class DeadLetter
{
    public Guid Id { get; private set; }

    /// <summary>
    /// The topic the CloudEvent names. Dapr keeps the original topic when it moves a message to a
    /// dead-letter topic, so this is where the message failed, e.g. transaction.analyzed.v1 (measured).
    /// </summary>
    public string Topic { get; private set; } = null!;

    /// <summary>The CloudEvent's source, in full; empty when the event has none.</summary>
    public string Source { get; private set; } = null!;

    /// <summary>The CloudEvent's id, in full.</summary>
    public string EventId { get; private set; } = null!;

    /// <summary>
    /// What makes a redelivery the same dead letter, as a SHA-256: of the topic, the source and the id, all
    /// in full, when the event has all three (CloudEvents makes source and id together unique); otherwise
    /// of the topic, the id and the whole body, since without an identity only the content tells two messages
    /// apart. For one that could not be read the id is a hash of its original bytes, so neither the same
    /// broken body on another topic nor two bodies whose text came out the same is taken for a copy, and
    /// neither is the same id from another source, an id that differs only in its last characters, or
    /// another message without a source. A hash keeps the unique index small however long the
    /// parts are. New keys are compared with the stored ones, so the way a key is built must not change.
    /// </summary>
    public string Key { get; private set; } = null!;

    /// <summary>The CloudEvent exactly as delivered, also when it is not valid JSON.</summary>
    public string Body { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    private DeadLetter() { } // EF Core

    public static DeadLetter Create(string topic, string source, string eventId, string body, DateTimeOffset receivedAt) => new()
    {
        Id = Guid.CreateVersion7(receivedAt),
        Topic = topic,
        Source = source,
        EventId = eventId,
        Key = KeyOf(topic, source, eventId, body),
        Body = body,
        ReceivedAt = receivedAt.ToUniversalTime()
    };

    private static string KeyOf(string topic, string source, string eventId, string body) =>
        topic.Length > 0 && source.Length > 0 && eventId.Length > 0
            ? Sha256Hex($"event:{Part(topic)}{Part(source)}{Part(eventId)}")
            : Sha256Hex($"body:{Part(topic)}{Part(eventId)}{body}");

    // Each part prefixed with its length in UTF-8 bytes, so the boundaries between them are unambiguous.
    private static string Part(string value) => $"{Encoding.UTF8.GetByteCount(value)}:{value}";

    private static string Sha256Hex(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
