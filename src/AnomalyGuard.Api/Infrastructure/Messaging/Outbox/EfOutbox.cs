using System.Text.Json;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Infrastructure.Persistence;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>
/// Adds outbox rows to the request's DbContext, so they are committed by the same SaveChanges and
/// database transaction as the rest of the use case.
/// </summary>
public sealed class EfOutbox(AnomalyGuardDbContext dbContext, TimeProvider timeProvider) : IOutbox
{
    public void Add<TMessage>(string topic, TMessage message) =>
        // Serialised now, so the stored row carries the message as it was when the data was saved, even
        // if the contract classes change before it is sent. (jsonb normalises key order and whitespace;
        // the JSON content is the same, and the sidecar re-serialises it into the CloudEvent anyway.)
        dbContext.OutboxMessages.Add(OutboxMessage.Create(
            topic, JsonSerializer.Serialize(message, ContractJson.Options), timeProvider.GetUtcNow()));
}
