using System.Net.Http.Json;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging;

/// <summary>
/// Publishes through the Dapr sidecar's HTTP API. The sidecar wraps the JSON in a CloudEvent and hands it
/// to the pub/sub component (Redis Streams here); this code knows neither the broker nor its client.
/// </summary>
public sealed class DaprAnalysisRequestPublisher(HttpClient httpClient, IOptions<DaprOptions> options)
    : IAnalysisRequestPublisher
{
    public async Task PublishAsync(AnalysisRequestedV1 message, CancellationToken cancellationToken)
    {
        try
        {
            // POST /v1.0/publish/{pubsub}/{topic}; JsonContent sends Content-Type: application/json, which
            // makes the sidecar put the payload into the CloudEvent's data field as JSON. The topic is part
            // of the versioned contract, so it stays in code; the component name is configuration.
            using var response = await httpClient.PostAsJsonAsync(
                $"/v1.0/publish/{options.Value.PubSubName}/{AnalysisRequestedV1.Topic}",
                message,
                ContractJson.Options,
                cancellationToken);

            // 204 means the broker accepted the message, not that anyone has received it.
            if (response.IsSuccessStatusCode)
                return;

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new AnalysisRequestPublishException(
                $"The Dapr sidecar rejected the message with {(int)response.StatusCode}: {body}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            // Covers both sending and reading an error response, so callers only see one exception type.
            throw new AnalysisRequestPublishException("Publishing to the Dapr sidecar failed.", ex);
        }
    }
}
