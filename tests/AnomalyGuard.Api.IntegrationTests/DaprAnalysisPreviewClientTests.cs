using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using AnomalyGuard.Api.Infrastructure.Serialization;
using AnomalyGuard.Api.Infrastructure.ServiceInvocation;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The Service Invocation call to the worker, with the Dapr sidecar replaced by a stub handler.</summary>
public sealed class DaprAnalysisPreviewClientTests
{
    private static readonly PreviewOptions Settings = new() { WorkerAppId = "anomaly-worker", Timeout = TimeSpan.FromSeconds(3) };

    private static PreviewAnalysisRequest ContractRequest() => JsonSerializer.Deserialize<PreviewAnalysisRequest>(
        File.ReadAllText("contracts/analysis-preview.request.json"), ContractJson.Options)!;

    private sealed class StubSidecar(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        public string? Body { get; private set; }

        /// <summary>As sent; read before the body, since reading it buffers the content and makes its length known.</summary>
        public long? ContentLength { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            ContentLength = request.Content?.Headers.ContentLength;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await respond(request, cancellationToken);
        }
    }

    private static StubSidecar Answering(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }));

    private static DaprAnalysisPreviewClient ClientFor(StubSidecar sidecar, TimeSpan? timeout = null) => new(
        new HttpClient(sidecar) { BaseAddress = new Uri("http://localhost:3500"), Timeout = timeout ?? Settings.Timeout },
        Options.Create(Settings));

    [Fact]
    public async Task Invokes_the_worker_by_app_id_and_reads_its_answer()
    {
        var sidecar = Answering(HttpStatusCode.OK, File.ReadAllText("contracts/analysis-preview.response.json"));

        var response = await ClientFor(sidecar).PreviewAsync(ContractRequest(), CancellationToken.None);

        Assert.Equal(HttpMethod.Post, sidecar.Request!.Method);
        Assert.Equal("http://localhost:3500/v1.0/invoke/anomaly-worker/method/analyze/preview", sidecar.Request.RequestUri!.ToString());
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(File.ReadAllText("contracts/analysis-preview.request.json")), JsonNode.Parse(sidecar.Body!)),
            $"Sent request differs from the contract:\n{sidecar.Body}");
        Assert.True(response.IsAnomaly);
        Assert.Equal(4.0, response.Score);
        Assert.Equal(4, response.Reasons.Count);
    }

    [Fact]
    public async Task Request_is_sent_with_its_length_so_that_the_sidecar_can_retry_it()
    {
        // Without Content-Length (chunked), Dapr 1.19 treats the body as a stream and does not retry the call
        // after a 5xx from the worker (worker-invocation.yaml), though the policy says it should.
        var sidecar = Answering(HttpStatusCode.OK, File.ReadAllText("contracts/analysis-preview.response.json"));

        await ClientFor(sidecar).PreviewAsync(ContractRequest(), CancellationToken.None);

        Assert.Equal(Encoding.UTF8.GetByteCount(sidecar.Body!), sidecar.ContentLength);
        Assert.Equal("application/json", sidecar.Request!.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Sidecar_that_cannot_reach_the_worker_is_reported_as_unavailable()
    {
        var sidecar = Answering(HttpStatusCode.InternalServerError,
            """{"errorCode":"ERR_DIRECT_INVOKE","message":"failed to invoke, id: anomaly-worker"}""");

        var exception = await Assert.ThrowsAsync<AnalysisWorkerUnavailableException>(() =>
            ClientFor(sidecar).PreviewAsync(ContractRequest(), CancellationToken.None));

        Assert.False(exception.TimedOut);
        Assert.Contains("ERR_DIRECT_INVOKE", exception.Message);
    }

    [Fact]
    public async Task Worker_that_does_not_answer_in_time_is_reported_as_timed_out_after_the_limit()
    {
        var hanging = new StubSidecar(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        });
        var clock = Stopwatch.StartNew();

        var exception = await Assert.ThrowsAsync<AnalysisWorkerUnavailableException>(() =>
            ClientFor(hanging, timeout: TimeSpan.FromMilliseconds(200)).PreviewAsync(ContractRequest(), CancellationToken.None));

        Assert.True(exception.TimedOut);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}");
    }

    [Fact]
    public async Task Unreadable_answer_is_reported_as_unavailable()
    {
        var sidecar = Answering(HttpStatusCode.OK, """{"isAnomaly": true}""");

        var exception = await Assert.ThrowsAsync<AnalysisWorkerUnavailableException>(() =>
            ClientFor(sidecar).PreviewAsync(ContractRequest(), CancellationToken.None));

        Assert.False(exception.TimedOut);
    }

    [Fact]
    public async Task Score_too_large_for_a_double_is_not_passed_on_as_a_success()
    {
        // Valid JSON that the adapter reads without error, as +Infinity, which cannot be written back as JSON.
        var contract = File.ReadAllText("contracts/analysis-preview.response.json");
        var body = contract.Replace("\"score\": 4.0", "\"score\": 1e999");
        Assert.NotEqual(contract, body);
        var handler = new PreviewAnalysisHandler(ClientFor(Answering(HttpStatusCode.OK, body)));

        var result = await handler.HandleAsync(ContractRequest(), CancellationToken.None);

        var unavailable = Assert.IsType<PreviewAnalysisResult.WorkerUnavailable>(result);
        Assert.Contains("score", unavailable.Reason);
    }

    [Fact]
    public async Task Cancellation_by_the_caller_is_not_reported_as_an_unavailable_worker()
    {
        var sidecar = Answering(HttpStatusCode.OK, "{}");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClientFor(sidecar).PreviewAsync(ContractRequest(), cancelled.Token));

        Assert.IsNotType<AnalysisWorkerUnavailableException>(exception);
    }
}
