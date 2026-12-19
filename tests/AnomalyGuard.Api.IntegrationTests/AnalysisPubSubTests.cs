using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Both ends of the analysis flow in the API, without Dapr: the request written to the outbox on
/// registration and the result delivered to the subscription endpoint as a CloudEvent.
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

    /// <summary>The CloudEvent the Dapr sidecar wraps <paramref name="data"/> in.</summary>
    private static string CloudEvent(JsonNode? data) => new JsonObject
    {
        ["specversion"] = "1.0",
        ["id"] = Guid.NewGuid().ToString(),
        ["type"] = "com.dapr.event.sent",
        ["source"] = "anomaly-worker",
        ["topic"] = TransactionAnalyzedV1.Topic,
        ["pubsubname"] = "eventbus",
        ["datacontenttype"] = "application/json",
        ["data"] = data
    }.ToJsonString();

    private Task<HttpResponseMessage> PostEventAsync(string body, HttpClient? client = null) =>
        (client ?? factory.CreateClient()).PostAsync(Endpoint, new StringContent(body, Encoding.UTF8, "application/cloudevents+json"));

    /// <summary>Delivers <paramref name="data"/> the way the Dapr sidecar does and returns the status it got back.</summary>
    private Task<string> DeliverAsync(JsonNode? data, HttpClient? client = null) => DeliverRawAsync(CloudEvent(data), client);

    private async Task<string> DeliverRawAsync(string body, HttpClient? client = null)
    {
        var response = await PostEventAsync(body, client);

        // Every outcome the app decides on is a 200; only an unexpected failure may be a 500 (= retry).
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()!;
    }

    private Task<int> CountAnalysesAsync(Guid transactionId) =>
        factory.WithDbContextAsync(db => db.Analyses.CountAsync(a => a.TransactionId == transactionId));

    [Fact]
    public async Task Registration_writes_a_request_pinned_to_the_current_profile_to_the_outbox()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var profile = await AddProfileAsync(accountId);

        var transactionId = await RegisterAsync(tenantId, accountId, amount: 5400m);

        var message = await factory.AnalysisRequestedFor(transactionId);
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

        Assert.Null((await factory.AnalysisRequestedFor(transactionId)).BehavioralProfile);
    }

    [Fact]
    public async Task Rejected_registration_leaves_nothing_in_the_outbox()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = factory.CreateClientFor(tenantId);
        var request = new
        {
            accountId,
            externalTransactionId = "same-id",
            amount = 10m,
            currency = "PLN",
            merchantId = "merchant-1",
            occurredAt = Now
        };
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/transactions", request)).StatusCode);
        var before = await factory.WithDbContextAsync(db => db.OutboxMessages.CountAsync());

        // The duplicate is rolled back, and with it the outbox row it would have added.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/transactions", request)).StatusCode);

        Assert.Equal(before, await factory.WithDbContextAsync(db => db.OutboxMessages.CountAsync()));
    }

    [Fact]
    public async Task Result_is_stored_and_shown_on_the_transaction()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var request = await factory.AnalysisRequestedFor(transactionId);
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
        var result = ResultFor(await factory.AnalysisRequestedFor(transactionId));

        Assert.Equal("SUCCESS", await DeliverAsync(result.DeepClone()));
        Assert.Equal("SUCCESS", await DeliverAsync(result.DeepClone()));

        Assert.Equal(1, await CountAnalysesAsync(transactionId));
    }

    [Fact]
    public async Task Concurrent_copies_of_a_result_store_one_analysis_and_are_all_acknowledged()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(await factory.AnalysisRequestedFor(transactionId));

        // Both copies are held right after finding no analysis, so both go on to insert and the primary
        // key has to decide; Task.WhenAll alone would not guarantee that they overlap there.
        var barrier = new TestBarrier(participants: 2);
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
            services.AddScoped<IAnalysisRepository>(provider => new AnalysisRepositoryWithBarrier(
                ActivatorUtilities.CreateInstance<AnalysisRepository>(provider), barrier))));
        var client = host.CreateClient();

        var statuses = await Task.WhenAll(
            DeliverAsync(result.DeepClone(), client), DeliverAsync(result.DeepClone(), client));

        Assert.Equal(2, barrier.Arrived);
        Assert.Equal(["SUCCESS", "SUCCESS"], statuses);
        Assert.Equal(1, await CountAnalysesAsync(transactionId));
    }

    [Fact]
    public async Task Failed_insert_of_the_analysis_is_not_acknowledged_and_the_redelivery_completes_it()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var result = ResultFor(await factory.AnalysisRequestedFor(transactionId));

        // Every insert into analyses fails while this constraint exists (NOT VALID: existing rows are not checked).
        await factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(
            "ALTER TABLE analyses ADD CONSTRAINT test_reject_inserts CHECK (false) NOT VALID"));
        try
        {
            var failed = await PostEventAsync(CloudEvent(result.DeepClone()));

            // Not a 2xx: Dapr treats it as "retry", so the message is not lost.
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal(0, await CountAnalysesAsync(transactionId));
        }
        finally
        {
            await factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(
                "ALTER TABLE analyses DROP CONSTRAINT test_reject_inserts"));
        }

        Assert.Equal("SUCCESS", await DeliverAsync(result.DeepClone()));
        Assert.Equal(1, await CountAnalysesAsync(transactionId));
    }

    [Fact]
    public async Task Request_accepted_by_the_broker_but_not_marked_as_sent_goes_out_again_unchanged()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);

        // The broker accepts the message, then the round's database connection dies before it commits.
        var terminated = 0L;
        factory.Publisher.AfterPublish = payload =>
        {
            if (payload.Contains(transactionId.ToString()))
                terminated = TerminateConnectionsInTransaction();
        };
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => factory.PublishOutboxAsync());
        }
        finally
        {
            factory.Publisher.AfterPublish = null;
        }
        Assert.Equal(1, terminated);

        // Still unsent, and not counted as a failed publish: it was the commit that failed.
        var row = await factory.WithDbContextAsync(async db =>
            (await db.OutboxMessages.AsNoTracking().ToListAsync()).Single(m => m.Payload.Contains(transactionId.ToString())));
        Assert.Null(row.PublishedAt);
        Assert.Equal(0, row.FailedAttempts);

        // The next round sends it again, byte for byte: same eventId, same analysisId.
        await factory.PublishOutboxAsync();
        var copies = factory.Publisher.Published
            .Where(m => m.Payload.Contains(transactionId.ToString())).Select(m => m.Payload).ToList();
        Assert.Equal(2, copies.Count);
        Assert.Equal(copies[0], copies[1]);
        var request = JsonSerializer.Deserialize<AnalysisRequestedV1>(copies[1], ContractJson.Options)!;
        var stored = await factory.WithDbContextAsync(db =>
            db.AnalysisRequests.AsNoTracking().SingleAsync(r => r.TransactionId == transactionId));
        Assert.Equal(stored.AnalysisId, request.AnalysisId);

        // The worker analyses both copies; the API keeps one analysis.
        foreach (var copy in copies)
        {
            var result = ResultFor(JsonSerializer.Deserialize<AnalysisRequestedV1>(copy, ContractJson.Options)!);
            Assert.Equal("SUCCESS", await DeliverAsync(result));
        }
        Assert.Equal(1, await CountAnalysesAsync(transactionId));
    }

    /// <summary>
    /// Kills the connection of the outbox round, which sits inside its transaction while it publishes.
    /// Tests of one class run one after another, so it is the only such connection.
    /// </summary>
    private long TerminateConnectionsInTransaction()
    {
        using var connection = new NpgsqlConnection(factory.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            """
            SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity
            WHERE datname = current_database() AND pid <> pg_backend_pid() AND state = 'idle in transaction'
            """, connection);
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public async Task Request_keeps_its_profile_and_model_after_a_new_profile_version_takes_over()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var v1 = await AddProfileAsync(accountId);
        var transactionId = await RegisterAsync(tenantId, accountId);

        // Version 2 takes over before the request has even been sent.
        var v2 = BehavioralProfile.Create(Guid.NewGuid(), accountId, 2, 900m, 950m, 9.9, Now.AddDays(-30), Now, Now);
        await factory.WithDbContextAsync(async db =>
        {
            (await db.BehavioralProfiles.SingleAsync(p => p.Id == v1.Id)).Retire();
            db.BehavioralProfiles.Add(v2);
            return await db.SaveChangesAsync();
        });

        await factory.PublishOutboxAsync();
        var sent = JsonSerializer.Deserialize<AnalysisRequestedV1>(
            factory.Publisher.Published.Single(m => m.Payload.Contains(transactionId.ToString())).Payload,
            ContractJson.Options)!;
        Assert.Equal(v1.Id, sent.BehavioralProfile?.ProfileId);
        Assert.Equal(1, sent.BehavioralProfile?.Version);
        Assert.Equal(120m, sent.BehavioralProfile?.MedianAmount);

        // A result based on the new version is not the result of this request.
        var basedOnV2 = ResultFor(sent);
        basedOnV2["behavioralProfileId"] = v2.Id;
        Assert.Equal("DROP", await DeliverAsync(basedOnV2));

        // The configured model has changed too by the time the result arrives; the request keeps its own.
        using var reconfigured = factory.WithWebHostBuilder(b => b.UseSetting("Analysis:ModelVersion", "rules-v1"));
        Assert.Equal("SUCCESS", await DeliverAsync(ResultFor(sent), reconfigured.CreateClient()));

        var analysis = await factory.WithDbContextAsync(db =>
            db.Analyses.AsNoTracking().SingleAsync(a => a.TransactionId == transactionId));
        Assert.Equal(v1.Id, analysis.BehavioralProfileId);
        Assert.Equal("rules-v0", analysis.ModelVersion);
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
        var result = ResultFor(await factory.AnalysisRequestedFor(transactionId));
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
        var result = ResultFor(await factory.AnalysisRequestedFor(transactionId));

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
        var result = ResultFor(await factory.AnalysisRequestedFor(transactionId));
        result["result"]!["modelVersion"] = null;

        Assert.Equal("DROP", await DeliverAsync(result));
        Assert.Equal(0, await CountAnalysesAsync(transactionId));
    }

    [Fact]
    public async Task Tenant_suspended_before_the_result_arrives_can_still_read_the_transaction_and_its_analysis()
    {
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var transactionId = await RegisterAsync(tenantId, accountId);
        var request = await factory.AnalysisRequestedFor(transactionId);
        await factory.SuspendTenantAsync(tenantId);

        Assert.Equal("SUCCESS", await DeliverAsync(ResultFor(request)));

        var response = await factory.CreateClientFor(tenantId).GetAsync($"/transactions/{transactionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(transactionId, body.GetProperty("id").GetGuid());
        Assert.Equal("rules-v0", body.GetProperty("analysis").GetProperty("modelVersion").GetString());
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
