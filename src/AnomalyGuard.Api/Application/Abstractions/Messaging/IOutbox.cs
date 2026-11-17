namespace AnomalyGuard.Api.Application.Abstractions.Messaging;

/// <summary>
/// Transactional outbox: a message added here is stored by the same <see cref="Persistence.IUnitOfWork"/>
/// save as the data it belongs to, and published to the broker afterwards by a background dispatcher.
/// </summary>
/// <remarks>
/// Either both the data and the message are committed or neither is, so a committed transaction can no
/// longer lose its analysis request. The price: publishing happens later (about a second) and at least
/// once, so a message may arrive twice and consumers must be idempotent.
/// </remarks>
public interface IOutbox
{
    /// <summary>Tracks <paramref name="message"/> for <paramref name="topic"/>; it is inserted when the unit of work is saved.</summary>
    void Add<TMessage>(string topic, TMessage message);
}
