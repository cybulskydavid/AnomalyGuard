using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Both ends of the analysis flow in the API, without Dapr: the request published after registration
/// (recorded by a fake publisher) and the result delivered to the subscription endpoint as a CloudEvent.
/// </summary>
public sealed class AnalysisPubSubTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset AnalyzedAt = new(2026, 11, 10, 12, 0, 3, TimeSpan.Zero);

    private const string Endpoint = "/events/transaction-analyzed";

    private async Task<Guid> RegisterAsync(Guid tenantId, Guid accountId, decimal amount = 100m)
    {
        var response = await factory.CreateClientFor(tenantId).PostAsJsonAsync("/transactions", new
        {
            accountId,
            externalTransactionId = Guid.NewGuid().ToString(),
            amount,
            currency = "PLN",
            merchantId = "merchant-1",
            merchantCategory = "electronics",
            occurredAt = Now
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();
    }

    private async Task<BehavioralProfile> AddProfileAsync(Guid accountId)
    {
        var profile = BehavioralProfile.Create(Guid.NewGuid(), accountId, 1, 120m, 150m, 3.2, Now.AddDays(-30), Now, Now);
        await factory.WithDbContextAsync(db =>
        {
            db.BehavioralProfiles.Add(profile);
            return db.SaveChangesAsync();
        });
        return profile;
    }

    /// <summary>What the worker would send back for <paramref name="request"/>; tests then change single fields.</summary>
    private static JsonObject ResultFor(AnalysisRequestedV1 request) => new()
    {
        ["eventId"] = Guid.NewGuid(),
        ["schemaVersion"] = 1,
        ["analysisId"] = request.AnalysisId,
        ["tenantId"] = request.TenantId,
        ["transactionId"] = request.TransactionId,
        ["behavioralProfileId"] = request.BehavioralProfile?.ProfileId,
        ["result"] = new JsonObject
        {
            ["isAnomaly"] = true,
            ["anomalyScore"] = 2.0,
            ["modelVersion"] = request.RequestedModelVersion,
            ["featureSchemaVersion"] = request.FeatureSchemaVersion,
            ["analyzedAt"] = AnalyzedAt
        }
    };

    /// <summary>Delivers <paramref name="data"/> the way the Dapr sidecar does and returns the status it got back.</summary>
    private async Task<string> DeliverAsync(JsonNode? data)
    {
        var cloudEvent = new JsonObject
        {
            ["specversion"] = "1.0",
            ["id"] = Guid.NewGuid().ToString(),
            ["type"] = "com.dapr.event.sent",
            ["source"] = "anomaly-worker",
            ["topic"] = TransactionAnalyzedV1.Topic,
            ["pubsubname"] = "eventbus",
            ["datacontenttype"] = "application/json",
            ["data"] = data
        };

        return await DeliverRawAsync(cloudEvent.ToJsonString());
    }

    private async Task<string> DeliverRawAsync(string body)
    {
        var response = await factory.CreateClient().PostAsync(
            Endpoint, new StringContent(body, Encoding.UTF8, "application/cloudevents+json"));

        // Every outcome the app decides on is a 200; only an unexpected failure may be a 500 (= retry).
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()!;
    }

    private Task<int> CountAnalysesAsync(Guid transactionId) =>
        factory.WithDbContextAsync(db => db.Analyses.CountAsync(a => a.TransactionId == transactionId));

    [Fact]
    public async Task Registration_publishes_a_request_pinned_to_the_current_profile()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var profile = await AddProfileAsync(accountId);

        var transactionId = await RegisterAsync(tenantId, accountId, amount: 5400m);

        var message = factory.Publisher.PublishedFor(transactionId);
        var stored = await factory.WithDbContextAsync(db =>
            db.AnalysisRequests.AsNoTracking().SingleAsync(r => r.TransactionId == transactionId));
        Assert.Equal(stored.AnalysisId, message.AnalysisId);
        Assert.Equal(profile.Id, stored.BehavioralProfileId);
        Assert.Equal(tenantId, message.TenantId);
        Assert.Equal(accountId, message.AccountId);
        Assert.Equal(5400m, message.Transaction.Amount);
        Assert.Equal(profile.Id, message.BehavioralProfile?.ProfileId);
        Assert.Equal(120m, message.BehavioralProfile?.MedianAmount);
        Assert.False(message.ProfileWasStale);
        Assert.Equal("rules-v0", message.RequestedModelVersion);
        Assert.Equal(1, message.FeatureSchemaVersion);
    }

    [Fact]
    public async Task Account_without_profile_is_requested_as_a_cold_start()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();

        var transactionId = await RegisterAsync(tenantId, accountId);

        Assert.Null(factory.Publisher.PublishedFor(transactionId).BehavioralProfile);
    }

    public static TheoryData<Exception> PublishFailures => new()
    {
        new AnalysisRequestPublishException("Simulated sidecar outage."),
        // Not a publish failure the publisher knows about; it must not escape after the commit either.
        new InvalidOperationException("Unexpected failure.")
    };

    [Theory]
    [MemberData(nameof(PublishFailures))]
    public async Task Failed_publish_still_registers_the_transaction_and_its_request(Exception failure)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        factory.Publisher.Failures[accountId] = failure;

        var transactionId = await RegisterAsync(tenantId, accountId);

        // The dual-write gap: the transaction is committed, but no worker will ever see the request.
        Assert.False(factory.Publisher.WasPublishedFor(transactionId));
        Assert.True(await factory.WithDbContextAsync(db => db.AnalysisRequests.AnyAsync(r => r.TransactionId == transactionId)));
    }

    [Fact]
    public async Task Result_is_stored_and_shown_on_the_transaction()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var request = factory.Publisher.PublishedFor(transactionId);
        var client = factory.CreateClientFor(tenantId);

        var before = await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}");
        Assert.Equal(JsonValueKind.Null, before.GetProperty("analysis").ValueKind);

        Assert.Equal("SUCCESS", await DeliverAsync(ResultFor(request)));

        var analysis = (await client.GetFromJsonAsync<JsonElement>($"/transactions/{transactionId}")).GetProperty("analysis");
        Assert.Equal(request.AnalysisId, analysis.GetProperty("analysisId").GetGuid());
        Assert.True(analysis.GetProperty("isAnomaly").GetBoolean());
        Assert.Equal(2.0, analysis.GetProperty("anomalyScore").GetDouble());
        Assert.Equal("rules-v0", analysis.GetProperty("modelVersion").GetString());
        Assert.Equal(AnalyzedAt, analysis.GetProperty("analyzedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Redelivered_result_is_acknowledged_without_a_second_analysis()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(factory.Publisher.PublishedFor(transactionId));

        Assert.Equal("SUCCESS", await DeliverAsync(result.DeepClone()));
        Assert.Equal("SUCCESS", await DeliverAsync(result.DeepClone()));

        Assert.Equal(1, await CountAnalysesAsync(transactionId));
    }

    [Fact]
    public async Task Concurrent_copies_of_a_result_store_one_analysis_and_are_all_acknowledged()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(factory.Publisher.PublishedFor(transactionId));

        var statuses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DeliverAsync(result.DeepClone())));

        Assert.All(statuses, status => Assert.Equal("SUCCESS", status));
        Assert.Equal(1, await CountAnalysesAsync(transactionId));
    }

    public static TheoryData<string> ResultsThatDoNotMatchTheRequest => new()
    {
        "analysisId",
        "transactionId",
        "behavioralProfileId",
        "modelVersion",
        "featureSchemaVersion",
        "schemaVersion",
        "result"
    };

    [Theory]
    [MemberData(nameof(ResultsThatDoNotMatchTheRequest))]
    public async Task Result_that_does_not_match_its_request_is_dropped(string field)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        await AddProfileAsync(accountId);
        var transactionId = await RegisterAsync(tenantId, accountId);
        var otherTransactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(factory.Publisher.PublishedFor(transactionId));
        var inner = result["result"]!.AsObject();

        switch (field)
        {
            case "analysisId": result["analysisId"] = Guid.NewGuid(); break;
            case "transactionId": result["transactionId"] = otherTransactionId; break;
            case "behavioralProfileId": result["behavioralProfileId"] = null; break;
            case "modelVersion": inner["modelVersion"] = "rules-v1"; break;
            case "featureSchemaVersion": inner["featureSchemaVersion"] = 2; break;
            case "schemaVersion": result["schemaVersion"] = 2; break;
            case "result": result.Remove("result"); break;
        }

        Assert.Equal("DROP", await DeliverAsync(result));
        Assert.Equal(0, await CountAnalysesAsync(transactionId));
        Assert.Equal(0, await CountAnalysesAsync(otherTransactionId));
    }

    public static TheoryData<string> RequiredResultFields => new()
    {
        "eventId", "schemaVersion", "analysisId", "transactionId", "behavioralProfileId", "result",
        "result.isAnomaly", "result.anomalyScore", "result.modelVersion", "result.featureSchemaVersion", "result.analyzedAt"
    };

    [Theory]
    [MemberData(nameof(RequiredResultFields))]
    public async Task Result_with_a_missing_field_is_dropped_instead_of_stored_with_a_default(string field)
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(factory.Publisher.PublishedFor(transactionId));

        var path = field.Split('.');
        var owner = path.Length == 1 ? result : result[path[0]]!.AsObject();
        Assert.True(owner.Remove(path[^1]));

        Assert.Equal("DROP", await DeliverAsync(result));
        Assert.Equal(0, await CountAnalysesAsync(transactionId));
    }

    [Fact]
    public async Task Result_with_null_where_the_contract_allows_none_is_dropped()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(factory.Publisher.PublishedFor(transactionId));
        result["result"]!["modelVersion"] = null;

        Assert.Equal("DROP", await DeliverAsync(result));
        Assert.Equal(0, await CountAnalysesAsync(transactionId));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"data": {"analysisId": 42}}""")]
    [InlineData("""{"id": "no data"}""")]
    public async Task Malformed_message_is_dropped_instead_of_retried_forever(string body)
    {
        Assert.Equal("DROP", await DeliverRawAsync(body));
    }

    [Fact]
    public void Request_message_matches_the_shared_contract()
    {
        var message = ContractExamples.AnalysisRequested();

        var actual = JsonSerializer.SerializeToNode(message, ContractJson.Options);
        var expected = JsonNode.Parse(File.ReadAllText("contracts/analysis-requested.v1.json"));

        Assert.True(JsonNode.DeepEquals(expected, actual), $"Serialised message differs from the contract:\n{actual}");
    }

    [Fact]
    public void Result_message_of_the_shared_contract_is_read_completely()
    {
        var message = JsonSerializer.Deserialize<TransactionAnalyzedV1>(
            File.ReadAllText("contracts/transaction-analyzed.v1.json"), ContractJson.Options)!;

        Assert.Equal(Guid.Parse("22222222-2222-4222-8222-222222222222"), message.AnalysisId);
        Assert.Equal(Guid.Parse("66666666-6666-4666-8666-666666666666"), message.TransactionId);
        Assert.Equal(Guid.Parse("77777777-7777-4777-8777-777777777777"), message.BehavioralProfileId);
        Assert.Equal(new TransactionAnalyzedV1.ResultData(
            true, 4.0, "rules-v0", 1, new DateTimeOffset(2026, 11, 15, 10, 0, 3, TimeSpan.Zero)), message.Result);
    }
}
