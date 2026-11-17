using System.Net.Http.Headers;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging;

/// <summary>Sends an already serialised message to a topic.</summary>
public interface IMessagePublisher
{
    /// <summary>Completes once the broker has accepted the message.</summary>
    /// <exception cref="PublishException">The message was not accepted, or the broker could not be reached.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    Task PublishAsync(string topic, string payload, CancellationToken cancellationToken);
}

/// <summary>The broker did not accept a message, or could not be reached.</summary>
public sealed class PublishException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Publishes through the Dapr sidecar's HTTP API. The sidecar wraps the JSON in a CloudEvent and hands it
/// to the pub/sub component (Redis Streams here); this code knows neither the broker nor its client.
/// </summary>
public sealed class DaprPublisher(HttpClient httpClient, IOptions<DaprOptions> options) : IMessagePublisher
{
    public async Task PublishAsync(string topic, string payload, CancellationToken cancellationToken)
    {
        try
        {
            // POST /v1.0/publish/{pubsub}/{topic}. Content-Type application/json makes the sidecar put the
            // payload into the CloudEvent's data field as JSON. The component name is configuration.
            using var content = new StringContent(payload);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await httpClient.PostAsync(
                $"/v1.0/publish/{options.Value.PubSubName}/{topic}", content, cancellationToken);

            // 204 means the broker accepted the message, not that anyone has received it.
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new PublishException($"The Dapr sidecar rejected the message with {(int)response.StatusCode}: {body}");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
                                   || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Covers sending, reading an error response and the HttpClient timeout, so callers see one
            // exception type for a failed publish. Cancellation by the caller is not a failure and is
            // left to propagate as OperationCanceledException.
            throw new PublishException("Publishing to the Dapr sidecar failed.", ex);
        }
    }
}
