using System.Collections.Concurrent;
using AnomalyGuard.Api.Infrastructure.Messaging;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Stands in for the Dapr sidecar: records what the outbox publishes, or fails while told to.</summary>
public sealed class RecordingMessagePublisher : IMessagePublisher
{
    private readonly ConcurrentQueue<(string Topic, string Payload)> _published = new();

    /// <summary>While true, every publish fails as if the sidecar were down.</summary>
    public bool Failing { get; set; }

    /// <summary>Messages containing one of these ids are always rejected, as a message the sidecar refuses.</summary>
    public ConcurrentDictionary<Guid, bool> Rejected { get; } = new();

    /// <summary>Optional pause per publish, to make concurrent dispatcher rounds overlap.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>Called with the payload after every successful publish, e.g. to break the round from the outside.</summary>
    public Action<string>? AfterPublish { get; set; }

    public IReadOnlyCollection<(string Topic, string Payload)> Published => _published;

    public async Task PublishAsync(string topic, string payload, CancellationToken cancellationToken)
    {
        // Like HttpClient: a cancelled caller gets OperationCanceledException, not a publish failure.
        cancellationToken.ThrowIfCancellationRequested();

        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, cancellationToken);

        if (Failing || Rejected.Keys.Any(id => payload.Contains(id.ToString())))
            throw new PublishException("Simulated sidecar outage.");

        _published.Enqueue((topic, payload));
        AfterPublish?.Invoke(payload);
    }

    /// <summary>How often a message containing <paramref name="id"/> was published.</summary>
    public int TimesPublished(Guid id) => _published.Count(m => m.Payload.Contains(id.ToString()));
}
