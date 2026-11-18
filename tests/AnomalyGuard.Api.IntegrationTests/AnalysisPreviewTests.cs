using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>POST /analysis/preview with the worker call faked; the Dapr adapter is tested in DaprAnalysisPreviewClientTests.</summary>
/// <remarks>Tests of one class run one after another, so they can switch the shared fake.</remarks>
public sealed class AnalysisPreviewTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private const string Route = "/analysis/preview";

    private static JsonObject ContractRequest() =>
        JsonNode.Parse(File.ReadAllText("contracts/analysis-preview.request.json"))!.AsObject();

    private Task<HttpResponseMessage> PreviewAsync(JsonNode request) =>
        factory.CreateClient().PostAsJsonAsync(Route, request);

    private async Task<HttpResponseMessage> PreviewFailingWithAsync(Exception failure)
    {
        factory.PreviewClient.Failure = failure;
        try
        {
            return await PreviewAsync(ContractRequest());
        }
        finally
        {
            factory.PreviewClient.Failure = null;
        }
    }

    [Fact]
    public async Task Preview_returns_the_workers_answer_and_stores_nothing()
    {
        var before = await CountRowsAsync();

        var response = await PreviewAsync(ContractRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("isAnomaly").GetBoolean());
        Assert.Equal(2.0, body.GetProperty("score").GetDouble());
        Assert.Equal("rules-v0", body.GetProperty("modelVersion").GetString());
        Assert.Equal(5400.00m, factory.PreviewClient.LastRequest?.Amount);
        Assert.Equal(120.00m, factory.PreviewClient.LastRequest?.Profile?.MedianAmount);
        // No Transaction, AnalysisRequest, outbox message or Analysis: the preview is read-only.
        Assert.Equal(before, await CountRowsAsync());
    }

    public static TheoryData<string, JsonNode?> InvalidFeatures => new()
    {
        { "amount", -1 },
        { "amount", 1.234 },
        { "currency", "pln" },
        { "currency", null },
        { "transactionsLast5Minutes", -1 },
        { "transactionsLast5Minutes", 31 }, // more than the 24-hour count of 30
        { "profile", JsonNode.Parse("""{"medianAmount": 1.234, "averageDailyTransactions": 3.2}""") }
    };

    [Theory]
    [MemberData(nameof(InvalidFeatures))]
    public async Task Invalid_features_are_rejected_without_calling_the_worker(string field, JsonNode? value)
    {
        var request = ContractRequest();
        request[field] = value?.DeepClone();
        var callsBefore = factory.PreviewClient.LastRequest;

        var response = await PreviewAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Same(callsBefore, factory.PreviewClient.LastRequest);
    }

    [Fact]
    public async Task Worker_that_does_not_answer_in_time_gives_504()
    {
        var response = await PreviewFailingWithAsync(new AnalysisWorkerUnavailableException("timeout", timedOut: true));

        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Worker_that_cannot_be_reached_gives_503()
    {
        var response = await PreviewFailingWithAsync(new AnalysisWorkerUnavailableException("ERR_DIRECT_INVOKE", timedOut: false));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private Task<(int, int, int, int)> CountRowsAsync() => factory.WithDbContextAsync(async db => (
        await db.Transactions.CountAsync(),
        await db.AnalysisRequests.CountAsync(),
        await db.OutboxMessages.CountAsync(),
        await db.Analyses.CountAsync()));
}
