using System.Diagnostics;
using System.Net;
using AnomalyGuard.Api.Infrastructure.Messaging;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The HTTP call to the Dapr sidecar, with the sidecar replaced by a stub handler.</summary>
public sealed class DaprPublisherTests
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

        /// <summary>Read while sending, because the publisher disposes the content afterwards.</summary>
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return respond(request);
        }
    }

    private const string Topic = "transaction.analysis-requested.v1";
    private const string Payload = """{"analysisId":"22222222-2222-4222-8222-222222222222"}""";

    private static DaprPublisher PublisherFor(StubSidecar sidecar) =>
        new(new HttpClient(sidecar) { BaseAddress = Settings.HttpEndpoint }, Options.Create(Settings));

    [Fact]
    public async Task Publishes_the_payload_as_json_to_the_configured_component_and_topic()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.NoContent));

        await PublisherFor(sidecar).PublishAsync(Topic, Payload, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, sidecar.Request!.Method);
        Assert.Equal(
            "http://localhost:3500/v1.0/publish/configured-bus/transaction.analysis-requested.v1",
            sidecar.Request.RequestUri!.ToString());
        Assert.Equal("application/json", sidecar.Request.Content!.Headers.ContentType!.MediaType);
        Assert.Equal(Payload, sidecar.Body);
    }

    [Fact]
    public async Task Rejection_by_the_sidecar_is_reported()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        await Assert.ThrowsAsync<PublishException>(() =>
            PublisherFor(sidecar).PublishAsync(Topic, Payload, CancellationToken.None));
    }

    [Fact]
    public async Task Failure_while_reading_the_error_response_is_reported_the_same_way()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new BrokenContent()
        });

        await Assert.ThrowsAsync<PublishException>(() =>
            PublisherFor(sidecar).PublishAsync(Topic, Payload, CancellationToken.None));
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
    public async Task Cancellation_by_the_caller_is_not_reported_as_a_failed_publish()
    {
        var sidecar = new StubSidecar(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PublisherFor(sidecar).PublishAsync(Topic, Payload, cancelled.Token));

        Assert.IsNotType<PublishException>(exception);
    }

    [Fact]
    public async Task Sidecar_that_does_not_answer_in_time_is_reported()
    {
        var hanging = new HangingSidecar();
        var publisher = new DaprPublisher(
            new HttpClient(hanging) { BaseAddress = Settings.HttpEndpoint, Timeout = TimeSpan.FromMilliseconds(100) },
            Options.Create(Settings));

        await Assert.ThrowsAsync<PublishException>(() => publisher.PublishAsync(Topic, Payload, CancellationToken.None));
    }

    private sealed class HangingSidecar : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        }
    }

    [Fact]
    public async Task Unreachable_sidecar_is_reported()
    {
        var sidecar = new StubSidecar(_ => throw new HttpRequestException("Connection refused"));

        await Assert.ThrowsAsync<PublishException>(() =>
            PublisherFor(sidecar).PublishAsync(Topic, Payload, CancellationToken.None));
    }
}
