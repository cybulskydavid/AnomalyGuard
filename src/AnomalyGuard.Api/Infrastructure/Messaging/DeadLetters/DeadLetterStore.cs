using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Records dead letters in dead_letters, each once; it only stores what the subscriber read from the delivery.</summary>
public sealed class DeadLetterStore(AnomalyGuardDbContext dbContext, TimeProvider timeProvider) : IDeadLetterStore
{
    public async Task<bool> RecordAsync(DeadLetterDelivery delivery, CancellationToken cancellationToken)
    {
        var letter = DeadLetter.Create(delivery.Topic, delivery.Source, delivery.EventId, delivery.Body, timeProvider.GetUtcNow());

        // A copy is the expected case, not an error: the unique index on the key decides within the statement,
        // also between copies that arrive at the same time. A copy inserts nothing and throws nothing, leaves
        // no ERROR in PostgreSQL's log and nothing tracked in the DbContext.
        var inserted = await dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO dead_letters (id, topic, source, event_id, key, body, received_at)
            VALUES ({letter.Id}, {letter.Topic}, {letter.Source}, {letter.EventId}, {letter.Key}, {letter.Body}, {letter.ReceivedAt})
            ON CONFLICT (key) DO NOTHING
            """, cancellationToken);

        return inserted == 1;
    }
}
