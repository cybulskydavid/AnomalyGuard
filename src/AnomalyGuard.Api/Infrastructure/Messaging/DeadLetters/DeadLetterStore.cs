using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Records dead letters. Delivery is at least once, so a copy of one already recorded is not stored again.</summary>
public sealed class DeadLetterStore(AnomalyGuardDbContext dbContext, TimeProvider timeProvider)
{
    /// <returns>The dead letter, and whether it was new (false: a copy of one already recorded).</returns>
    public async Task<(DeadLetter Letter, bool IsNew)> RecordAsync(string body, CancellationToken cancellationToken)
    {
        var (topic, source, eventId) = Identify(body);
        var letter = DeadLetter.Create(topic, source, eventId, body, timeProvider.GetUtcNow());
        dbContext.DeadLetters.Add(letter);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return (letter, true);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Not stored; detached, or the next save on this context would try to insert it again.
            dbContext.Entry(letter).State = EntityState.Detached;
            return (letter, false);
        }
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
