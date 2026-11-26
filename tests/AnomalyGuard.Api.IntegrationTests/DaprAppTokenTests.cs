using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Presentation.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>With Dapr:AppApiToken set, only calls carrying it (the sidecar's) reach the event endpoints.</summary>
public sealed class DaprAppTokenTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private const string Token = "token-of-the-sidecar";

    /// <summary>Every endpoint the sidecar calls, with the status it answers a body it cannot use.</summary>
    public static TheoryData<string, string> SidecarEndpoints => new()
    {
        { TransactionAnalyzedSubscriber.Route, "DROP" }, // not a readable result
        { DeadLetterSubscriber.Route, "SUCCESS" }         // recorded as an unreadable dead letter
    };

    public static TheoryData<string, string?> RoutesAndWrongTokens()
    {
        var data = new TheoryData<string, string?>();
        foreach (var route in new[] { TransactionAnalyzedSubscriber.Route, DeadLetterSubscriber.Route })
            foreach (var token in new[] { null, "a guess", "token-of-the-sidecar " })
                data.Add(route, token);
        return data;
    }

    private WebApplicationFactory<Program> Secured() =>
        factory.WithWebHostBuilder(builder => builder.UseSetting("Dapr:AppApiToken", Token));

    private static HttpRequestMessage Delivery(string route, string? token)
    {
        // Not a usable message: once admitted, the endpoint answers 200 with its status, which tells it apart
        // from the 401 of the token check.
        var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        if (token is not null)
            request.Headers.Add(DaprAppToken.HeaderName, token);
        return request;
    }

    [Theory]
    [MemberData(nameof(RoutesAndWrongTokens))]
    public async Task Delivery_without_the_sidecars_token_is_rejected(string route, string? token)
    {
        using var secured = Secured();

        var response = await secured.CreateClient().SendAsync(Delivery(route, token));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(SidecarEndpoints))]
    public async Task Delivery_with_the_sidecars_token_reaches_the_subscriber(string route, string status)
    {
        using var secured = Secured();

        var response = await secured.CreateClient().SendAsync(Delivery(route, Token));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(status, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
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
