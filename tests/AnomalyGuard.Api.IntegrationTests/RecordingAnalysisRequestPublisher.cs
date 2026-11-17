using System.Collections.Concurrent;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Analyses.Contracts;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Stands in for the Dapr sidecar: records published messages, or fails for chosen accounts.</summary>
public sealed class RecordingAnalysisRequestPublisher : IAnalysisRequestPublisher
{
    private readonly ConcurrentQueue<AnalysisRequestedV1> _published = new();

    /// <summary>Accounts whose messages fail with the given exception, e.g. as if the sidecar were down.</summary>
    public ConcurrentDictionary<Guid, Exception> Failures { get; } = new();

    public Task PublishAsync(AnalysisRequestedV1 message, CancellationToken cancellationToken)
    {
        if (Failures.TryGetValue(message.AccountId, out var failure))
            throw failure;

        _published.Enqueue(message);
        return Task.CompletedTask;
    }

    public AnalysisRequestedV1 PublishedFor(Guid transactionId) =>
        Assert.Single(_published, m => m.TransactionId == transactionId);

    public bool WasPublishedFor(Guid transactionId) => _published.Any(m => m.TransactionId == transactionId);
}
