using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Records dead letters. Delivery is at least once, so a copy of one already recorded is not stored again.</summary>
public sealed class DeadLetterStore(AnomalyGuardDbContext dbContext, TimeProvider timeProvider)
{
    /// <returns>The dead letter, and whether it was new (false: a copy of one already recorded).</returns>
    public async Task<(DeadLetter Letter, bool IsNew)> RecordAsync(string body, CancellationToken cancellationToken)
    {
        var (topic, source, eventId) = Identify(body);
        var letter = DeadLetter.Create(topic, source, eventId, body, timeProvider.GetUtcNow());

        // A copy is the expected case, not an error: the unique index on the key decides within the statement,
        // also between copies that arrive at the same time. A copy inserts nothing and throws nothing, leaves
        // no ERROR in PostgreSQL's log and nothing tracked in the DbContext.
        var inserted = await dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO dead_letters (id, topic, source, event_id, key, body, received_at)
            VALUES ({letter.Id}, {letter.Topic}, {letter.Source}, {letter.EventId}, {letter.Key}, {letter.Body}, {letter.ReceivedAt})
            ON CONFLICT (key) DO NOTHING
            """, cancellationToken);

        return (letter, inserted == 1);
    }

    /// <summary>
    /// Topic, source and id from the CloudEvent, each empty when missing (the key then comes from the body,
    /// see <see cref="DeadLetter.Key"/>). One that cannot be read is shown with a hash of its body as its id.
    /// </summary>
    private static (string Topic, string Source, string EventId) Identify(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("topic", out var topic) && topic.ValueKind == JsonValueKind.String
                && root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                return (topic.GetString()!,
                    root.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String ? source.GetString()! : "",
                    id.GetString()!);
        }
        catch (JsonException)
        {
            // Not even JSON; recorded as it is.
        }

        return ("(unreadable)", "", "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))));
    }
}
