using System.Security.Cryptography;
using System.Text;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>
/// A message Dapr moved to a dead-letter topic: it failed every retry, or its consumer rejected it (DROP).
/// Technical record, not part of the domain: kept for a person to look at; nothing processes it again.
/// </summary>
/// <remarks>
/// The text columns cannot hold a NUL character, so every NUL is stored as U+FFFD; the key is computed from
/// the values as delivered, before that.
/// </remarks>
public sealed class DeadLetter
{
    public Guid Id { get; private set; }

    /// <summary>
    /// The topic the message was published to. Dapr keeps it when it moves a message to a dead-letter topic, so
    /// this is where the message failed, e.g. transaction.analyzed.v1 (measured); "(unreadable)" when not even
    /// that is known.
    /// </summary>
    public string Topic { get; private set; } = null!;

    /// <summary>The CloudEvent's source, in full; empty when it has none or the identity cannot be read.</summary>
    public string Source { get; private set; } = null!;

    /// <summary>The CloudEvent's id as its sender gave it, in full; empty when the identity cannot be read.</summary>
    public string EventId { get; private set; } = null!;

    /// <summary>
    /// What makes a redelivery the same dead letter, as a SHA-256 of one of two things:
    /// <list type="bullet">
    /// <item>the topic, the source and the id, all in full, when the event has all three (CloudEvents makes
    /// source and id together unique), so neither the same id from another source nor an id that differs only
    /// in its last characters is taken for a copy;</item>
    /// <item>otherwise the topic and the bytes as published: without an identity only the content tells two
    /// messages apart, so the same content on another topic is another dead letter too.</item>
    /// </list>
    /// A hash keeps the unique index small however long the parts are.
    /// </summary>
    public string Key { get; private set; } = null!;

    /// <summary>The message as published, as text; bytes that are not UTF-8 become U+FFFD.</summary>
    public string Body { get; private set; } = null!;

    public DateTimeOffset ReceivedAt { get; private set; }

    private DeadLetter() { } // EF Core

    public static DeadLetter Create(string topic, string source, string eventId, byte[] body, DateTimeOffset receivedAt) => new()
    {
        Id = Guid.CreateVersion7(receivedAt),
        Topic = Storable(topic),
        Source = Storable(source),
        EventId = Storable(eventId),
        Key = KeyOf(topic, source, eventId, body),
        Body = Storable(Encoding.UTF8.GetString(body)),
        ReceivedAt = receivedAt.ToUniversalTime()
    };

    private static string KeyOf(string topic, string source, string eventId, byte[] body) =>
        topic.Length > 0 && source.Length > 0 && eventId.Length > 0
            ? Sha256Hex(Encoding.UTF8.GetBytes($"event:{Part(topic)}{Part(source)}{Part(eventId)}"))
            : Sha256Hex([.. Encoding.UTF8.GetBytes($"body:{Part(topic)}"), .. body]);

    // Each part prefixed with its length in UTF-8 bytes, so the boundaries between them are unambiguous.
    private static string Part(string value) => $"{Encoding.UTF8.GetByteCount(value)}:{value}";

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string Storable(string text) => text.Contains('\0') ? text.Replace('\0', '\uFFFD') : text;
}
