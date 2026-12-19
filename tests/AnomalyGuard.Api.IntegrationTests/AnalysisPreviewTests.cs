using System.Net;
using System.Net.Http.Json;
using System.Text;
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

    [Fact]
    public async Task Amounts_may_also_be_sent_as_json_numbers()
    {
        // The contract writes money as strings; a client of the public endpoint may still send numbers.
        var request = ContractRequest();
        request["amount"] = 5400.10m;
        request["profile"]!["medianAmount"] = 120.00m;

        var response = await PreviewAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5400.10m, factory.PreviewClient.LastRequest?.Amount);
        Assert.Equal(120.00m, factory.PreviewClient.LastRequest?.Profile?.MedianAmount);
    }

    public static TheoryData<string, JsonNode?> InvalidFeatures => new()
    {
        { "amount", -1 },
        { "amount", 1.234 },
        { "amount", "9999999999999999.990000000000001" },              // would be rounded to a valid amount
        { "amount", JsonNode.Parse("9999999999999999.990000000000001") }, // the same as a JSON number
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

    [Theory]
    [InlineData("amount")]
    [InlineData("currency")]
    [InlineData("transactionsLast5Minutes")]
    [InlineData("transactionsLast24Hours")]
    [InlineData("isNewMerchant")]
    [InlineData("profile.medianAmount")]
    [InlineData("profile.averageDailyTransactions")]
    public async Task Missing_features_are_rejected_instead_of_becoming_zero_or_false(string path)
    {
        var request = ContractRequest();
        var names = path.Split('.');
        var owner = names.Length == 1 ? request : request[names[0]]!.AsObject();
        Assert.True(owner.Remove(names[^1]), $"The contract example has no {path}.");
        var callsBefore = factory.PreviewClient.LastRequest;

        var response = await PreviewAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Same(callsBefore, factory.PreviewClient.LastRequest);
        var detail = await ProblemDetailAsync(response);
        Assert.Contains($"'{names[^1]}'", detail);
        Assert.DoesNotContain(nameof(AnomalyGuard), detail); // no internal .NET type names
    }

    [Fact]
    public async Task Value_of_the_wrong_type_is_reported_by_its_json_path()
    {
        var request = ContractRequest();
        request["profile"]!["medianAmount"] = "a lot";

        var response = await PreviewAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var detail = await ProblemDetailAsync(response);
        Assert.Contains("$.profile.medianAmount", detail);
        Assert.DoesNotContain(nameof(AnomalyGuard), detail);
    }

    [Theory]
    [InlineData("abc", "must be a plain decimal")]
    [InlineData("100000000000000000000000000000", "at most 28 digits")]
    public async Task Unreadable_amount_says_what_is_wrong_with_it(string amount, string expected)
    {
        var request = ContractRequest();
        request["amount"] = amount;

        var response = await PreviewAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var detail = await ProblemDetailAsync(response);
        Assert.Contains("$.amount", detail);
        Assert.Contains(expected, detail);
    }

    private static async Task<string> ProblemDetailAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString()!;

    [Fact]
    public async Task Charset_may_be_in_quotes()
    {
        var content = new StringContent(ContractRequest().ToJsonString());
        content.Headers.Remove("Content-Type");
        content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=\"utf-8\"");

        var response = await factory.CreateClient().PostAsync(Route, content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Request_without_a_profile_is_scored_as_a_cold_start()
    {
        var request = ContractRequest();
        request.Remove("profile");
        var callsBefore = factory.PreviewClient.LastRequest;

        var response = await PreviewAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotSame(callsBefore, factory.PreviewClient.LastRequest);
        Assert.Null(factory.PreviewClient.LastRequest!.Profile);
    }

    [Theory]
    [InlineData("null", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("", "application/json", HttpStatusCode.BadRequest)]
    [InlineData("amount=5400", "text/plain", HttpStatusCode.UnsupportedMediaType)]
    public async Task Body_that_is_not_a_json_object_is_rejected(string body, string mediaType, HttpStatusCode expected)
    {
        var callsBefore = factory.PreviewClient.LastRequest;

        var response = await factory.CreateClient().PostAsync(Route, new StringContent(body, Encoding.UTF8, mediaType));

        Assert.Equal(expected, response.StatusCode);
        Assert.Same(callsBefore, factory.PreviewClient.LastRequest);
    }

    public static TheoryData<PreviewAnalysisResponse> UnusableAnswers => new()
    {
        FakeAnalysisPreviewClient.Anomaly with { Score = double.PositiveInfinity },
        FakeAnalysisPreviewClient.Anomaly with { Score = double.NaN },
        FakeAnalysisPreviewClient.Anomaly with { ModelVersion = " " },
        FakeAnalysisPreviewClient.Anomaly with { Reasons = ["amount", ""] }
    };

    [Theory]
    [MemberData(nameof(UnusableAnswers))]
    public async Task Answer_that_cannot_be_used_gives_503_instead_of_a_success(PreviewAnalysisResponse answer)
    {
        factory.PreviewClient.Answer = answer;
        try
        {
            var response = await PreviewAsync(ContractRequest());

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
        finally
        {
            factory.PreviewClient.Answer = FakeAnalysisPreviewClient.Anomaly;
        }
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
