using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Settings from configuration reach the code, and invalid ones stop the app at startup.</summary>
public sealed class ConfigurationTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    [Fact]
    public async Task Configured_model_version_is_pinned_and_published()
    {
        using var configured = factory.WithWebHostBuilder(b => b.UseSetting("Analysis:ModelVersion", "rules-v9"));
        var (tenantId, accountId) = await factory.CreateTenantWithAccountAsync();
        var client = configured.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());

        var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId,
            externalTransactionId = Guid.NewGuid().ToString(),
            amount = 10m,
            currency = "PLN",
            merchantId = "merchant-1",
            occurredAt = AnomalyGuardApiFactory.Start
        });
        response.EnsureSuccessStatusCode();
        var transactionId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transactionId").GetGuid();

        Assert.Equal("rules-v9", (await factory.AnalysisRequestedFor(transactionId)).RequestedModelVersion);
    }

    [Theory]
    [InlineData("Dapr:HttpEndpoint", "")]
    [InlineData("Dapr:PubSubName", "")]
    [InlineData("Dapr:PublishTimeout", "00:00:00")]
    [InlineData("Analysis:ModelVersion", "")]
    [InlineData("Analysis:ProfileFreshnessLimit", "00:00:00")]
    [InlineData("Outbox:PollingInterval", "00:00:00")]
    [InlineData("Outbox:RetryDelay", "00:00:00")]
    [InlineData("Outbox:MaxRetryDelay", "00:00:00")]
    [InlineData("Outbox:BatchSize", "0")]
    [InlineData("Outbox:Cleanup:RetainPublishedFor", "00:00:00")]
    [InlineData("Outbox:Cleanup:Interval", "00:00:00")]
    [InlineData("Outbox:Cleanup:RetryDelay", "00:00:00")]
    [InlineData("Outbox:Cleanup:BatchSize", "0")]
    [InlineData("DeadLetters:RetainFor", "00:00:00")]
    [InlineData("DeadLetters:CleanupInterval", "00:00:00")]
    [InlineData("DeadLetters:RetryDelay", "00:00:00")]
    [InlineData("DeadLetters:CleanupBatchSize", "0")]
    [InlineData("Preview:WorkerAppId", "")]
    [InlineData("Preview:Timeout", "00:00:00")]
    public void Invalid_setting_stops_the_app_at_startup(string key, string value)
    {
        using var misconfigured = factory.WithWebHostBuilder(b => b.UseSetting(key, value));

        var exception = Assert.ThrowsAny<Exception>(() => misconfigured.CreateClient());

        var validation = exception as OptionsValidationException ?? exception.InnerException as OptionsValidationException;
        Assert.NotNull(validation);
    }
}
