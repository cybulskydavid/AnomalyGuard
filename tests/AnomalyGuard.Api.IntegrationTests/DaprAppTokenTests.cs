using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Presentation.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>With Dapr:AppApiToken set, only calls carrying it (the sidecar's) reach the event endpoint.</summary>
public sealed class DaprAppTokenTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private const string Token = "token-of-the-sidecar";

    private WebApplicationFactory<Program> Secured() =>
        factory.WithWebHostBuilder(builder => builder.UseSetting("Dapr:AppApiToken", Token));

    private static HttpRequestMessage Delivery(string? token)
    {
        // Not a readable message: once admitted, the subscriber answers DROP (200), which tells it apart
        // from the 401 of the token check.
        var request = new HttpRequestMessage(HttpMethod.Post, TransactionAnalyzedSubscriber.Route)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        if (token is not null)
            request.Headers.Add(DaprAppToken.HeaderName, token);
        return request;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a guess")]
    [InlineData("token-of-the-sidecar ")]
    public async Task Delivery_without_the_sidecars_token_is_rejected(string? token)
    {
        using var secured = Secured();

        var response = await secured.CreateClient().SendAsync(Delivery(token));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Delivery_with_the_sidecars_token_reaches_the_subscriber()
    {
        using var secured = Secured();

        var response = await secured.CreateClient().SendAsync(Delivery(Token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("DROP", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Public_endpoints_need_no_token()
    {
        using var secured = Secured();

        var response = await secured.CreateClient().PostAsJsonAsync("/analysis/preview",
            JsonDocument.Parse(File.ReadAllText("contracts/analysis-preview.request.json")).RootElement);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
