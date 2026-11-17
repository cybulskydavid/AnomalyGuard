using System.Net;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Infrastructure.Messaging;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The HTTP call to the Dapr sidecar, with the sidecar replaced by a stub handler.</summary>
public sealed class DaprAnalysisRequestPublisherTests
{
    private static readonly DaprOptions Settings = new()
    {
        HttpEndpoint = new Uri("http://localhost:3500"),
        PubSubName = "configured-bus",
        PublishTimeout = TimeSpan.FromSeconds(5)
    };

    private sealed class StubSidecar(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(respond(request));
        }
    }

    private static DaprAnalysisRequestPublisher PublisherFor(StubSidecar sidecar) =>
        new(new HttpClient(sidecar) { BaseAddress = Settings.HttpEndpoint }, Options.Create(Settings));

    [Fact]
    public async Task Publishes_json_to_the_configured_component_and_contract_topic()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await PublisherFor(sidecar).PublishAsync(ContractExamples.AnalysisRequested(), CancellationToken.None);

        Assert.Equal(HttpMethod.Post, sidecar.Request!.Method);
        Assert.Equal(
            "http://localhost:3500/v1.0/publish/configured-bus/transaction.analysis-requested.v1",
            sidecar.Request.RequestUri!.ToString());
        Assert.Equal("application/json", sidecar.Request.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Rejection_by_the_sidecar_is_reported()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<AnalysisRequestPublishException>(() =>
            PublisherFor(sidecar).PublishAsync(ContractExamples.AnalysisRequested(), CancellationToken.None));
    }

    [Fact]
    public async Task Failure_while_reading_the_error_response_is_reported_the_same_way()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new BrokenContent()
        });

        await Assert.ThrowsAsync<AnalysisRequestPublishException>(() =>
            PublisherFor(sidecar).PublishAsync(ContractExamples.AnalysisRequested(), CancellationToken.None));
    }

    /// <summary>A response body whose connection drops while it is being read.</summary>
    private sealed class BrokenContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context) =>
            throw new IOException("Connection reset while reading the body.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task Unreachable_sidecar_is_reported()
    {
        var sidecar = new StubSidecar(_ => throw new HttpRequestException("Connection refused"));

        await Assert.ThrowsAsync<AnalysisRequestPublishException>(() =>
            PublisherFor(sidecar).PublishAsync(ContractExamples.AnalysisRequested(), CancellationToken.None));
    }
}
