namespace AnomalyGuard.Api.Application.Abstractions.Messaging;

/// <summary>
/// A message Dapr moved to a dead-letter topic, as delivered: the identity its CloudEvent gives (each part empty
/// when missing) and the body in full, also when it could not be read.
/// </summary>
public sealed record DeadLetterDelivery(string Topic, string Source, string EventId, string Body);

/// <summary>
/// Records dead letters for a person to look at; nothing processes them again. Delivery is at least once, so a
/// copy of one already recorded is not stored again.
/// </summary>
public interface IDeadLetterStore
{
    /// <returns>True when the dead letter was recorded now; false when it is a copy of one recorded before.</returns>
    Task<bool> RecordAsync(DeadLetterDelivery delivery, CancellationToken cancellationToken);
}
