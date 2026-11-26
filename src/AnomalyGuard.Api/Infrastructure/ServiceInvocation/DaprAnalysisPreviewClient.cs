using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using AnomalyGuard.Api.Infrastructure.Serialization;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.ServiceInvocation;

/// <summary>
/// Calls the worker through the local Dapr sidecar's Service Invocation API. The code names the worker by
/// its app id only; the sidecars find each other and forward the request and the answer.
/// </summary>
public sealed class DaprAnalysisPreviewClient(HttpClient httpClient, IOptions<PreviewOptions> options) : IAnalysisPreviewClient
{
    public async Task<PreviewAnalysisResponse> PreviewAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken)
    {
        try
        {
            // Serialized up front, so the request carries its Content-Length. PostAsJsonAsync streams the JSON
            // without one, and Dapr 1.19 does not retry a request body it takes for a stream: after a 5xx
            // from the worker it passed the error on instead of retrying as worker-invocation.yaml says
            // (measured). The body is a few hundred bytes.
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(request, ContractJson.Options));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

            // POST /v1.0/invoke/{app-id}/method/{method}: no broker involved, the caller waits for the answer.
            using var response = await httpClient.PostAsync(
                $"/v1.0/invoke/{options.Value.WorkerAppId}/method/analyze/preview", content, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                // Also how the sidecar reports a worker it cannot reach (500, ERR_DIRECT_INVOKE).
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new AnalysisWorkerUnavailableException(
                    $"The worker call failed with {(int)response.StatusCode}: {body}", timedOut: false);
            }

            return await response.Content.ReadFromJsonAsync<PreviewAnalysisResponse>(ContractJson.Options, cancellationToken)
                ?? throw new AnalysisWorkerUnavailableException("The worker answered without a body.", timedOut: false);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout ran out; cancellation by the caller is left to propagate.
            throw new AnalysisWorkerUnavailableException("The worker did not answer in time.", timedOut: true, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
        {
            throw new AnalysisWorkerUnavailableException("The worker could not be called or its answer not read.", timedOut: false, ex);
        }
    }
}
