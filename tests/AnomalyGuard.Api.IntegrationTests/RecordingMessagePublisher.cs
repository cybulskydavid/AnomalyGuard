using System.Collections.Concurrent;
using AnomalyGuard.Api.Infrastructure.Messaging;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Stands in for the Dapr sidecar: records what the outbox publishes, or fails while told to.</summary>
public sealed class RecordingMessagePublisher : IMessagePublisher
{
    private readonly ConcurrentQueue<(string Topic, string Payload)> _published = new();

    /// <summary>While true, every publish fails as if the sidecar were down.</summary>
    public bool Failing { get; set; }

    /// <summary>Optional pause per publish, to make concurrent dispatcher rounds overlap.</summary>
    public TimeSpan Delay { get; set; }

    public IReadOnlyCollection<(string Topic, string Payload)> Published => _published;

    public async Task PublishAsync(string topic, string payload, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, cancellationToken);

        if (Failing)
            throw new PublishException("Simulated sidecar outage.");

        _published.Enqueue((topic, payload));
    }

    /// <summary>How often a message containing <paramref name="id"/> was published.</summary>
    public int TimesPublished(Guid id) => _published.Count(m => m.Payload.Contains(id.ToString()));
}
