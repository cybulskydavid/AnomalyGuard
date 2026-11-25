namespace AnomalyGuard.Api.Application.Abstractions.Messaging;

/// <summary>
/// A message Dapr moved to a dead-letter topic, as it was published: the identity its CloudEvent gives, and its
/// bytes, also when they are no CloudEvent at all.
/// </summary>
/// <param name="Topic">The topic it was published to; "(unreadable)" when not even that is known.</param>
/// <param name="Source">The CloudEvent's source; empty when it has none or the identity cannot be read.</param>
/// <param name="EventId">The CloudEvent's id as its sender gave it; empty when the identity cannot be read.</param>
/// <param name="Body">The message's bytes as published.</param>
public sealed record DeadLetterDelivery(string Topic, string Source, string EventId, byte[] Body);

/// <summary>
/// Records dead letters for a person to look at; nothing processes them again. Delivery is at least once, so a
/// copy of one already recorded is not stored again.
/// </summary>
public interface IDeadLetterStore
{
    /// <returns>True when the dead letter was recorded now; false when it is a copy of one recorded before.</returns>
    Task<bool> RecordAsync(DeadLetterDelivery delivery, CancellationToken cancellationToken);
}
