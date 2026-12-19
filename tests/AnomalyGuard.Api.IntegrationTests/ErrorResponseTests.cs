using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Errors have a problem details body in every environment, also outside Development, where the other tests run.</summary>
public sealed class ErrorResponseTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private const string Secret = "internal details";

    private sealed class BrokenPreviewClient : IAnalysisPreviewClient
    {
        public Task<PreviewAnalysisResponse> PreviewAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Secret);
    }

    private WebApplicationFactory<Program> In(string environment) => factory.WithWebHostBuilder(builder => builder
        .UseEnvironment(environment)
        .ConfigureTestServices(services => services.AddSingleton<IAnalysisPreviewClient, BrokenPreviewClient>()));

    private static async Task<string?> DetailAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((int)status, problem.GetProperty("status").GetInt32());
        return problem.TryGetProperty("detail", out var detail) ? detail.GetString() : null;
    }

    public static TheoryData<string, string, string> UnreadableBodies()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var environment in new[] { "Production", "Development" })
        {
            data.Add(environment, "{", "not valid JSON");
            data.Add(environment, """{"accountId": "nope"}""", "$.accountId");
            data.Add(environment, """{"amount": "abc"}""", "$.amount cannot be read. A money amount must be");
            // One digit, but 30 without the exponent.
            data.Add(environment, """{"amount": 1e29}""", "at most 28 digits when written without an exponent");
            data.Add(environment, """{"occurredAt": "2026-11-16T10:00:00"}""", "$.occurredAt cannot be read. A timestamp must be");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(UnreadableBodies))]
    public async Task Unreadable_request_says_what_is_wrong(string environment, string body, string expected)
    {
        using var app = In(environment);
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", Guid.NewGuid().ToString());

        var response = await client.PostAsync("/transactions", new StringContent(body, Encoding.UTF8, "application/json"));

        var detail = await DetailAsync(response, HttpStatusCode.BadRequest);
        Assert.Contains(expected, detail);
        Assert.DoesNotContain("System.", detail);
        Assert.DoesNotContain("AnomalyGuard", detail);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task Unhandled_exception_has_a_body_without_internal_details(string environment)
    {
        using var app = In(environment);

        var response = await app.CreateClient().PostAsync("/analysis/preview", new StringContent(
            File.ReadAllText("contracts/analysis-preview.request.json"), Encoding.UTF8, "application/json"));

        await DetailAsync(response, HttpStatusCode.InternalServerError);
        Assert.DoesNotContain(Secret, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/transactions", null)]
    [InlineData("/transactions", "application/json; charset=nope")]
    [InlineData("/transactions", "application/json; charset=utf-7")] // known to .NET, which refuses it
    [InlineData("/analysis/preview", null)]
    [InlineData("/analysis/preview", "application/json; charset=nope")]
    [InlineData("/analysis/preview", "application/json; charset=utf-7")]
    public async Task Body_not_declared_as_readable_json_gives_415(string route, string? contentType)
    {
        using var app = In("Production");
        var content = new StringContent(File.ReadAllText("contracts/analysis-preview.request.json"));
        content.Headers.Remove("Content-Type");
        if (contentType is not null)
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);

        await DetailAsync(await app.CreateClient().PostAsync(route, content), HttpStatusCode.UnsupportedMediaType);
    }

    [Theory]
    [InlineData("POST", "/transactions", HttpStatusCode.BadRequest)]      // the body, unreadable
    [InlineData("POST", "/analysis/preview", HttpStatusCode.BadRequest)]
    [InlineData("GET", "/nope", HttpStatusCode.NotFound)]
    [InlineData("DELETE", "/transactions", HttpStatusCode.MethodNotAllowed)]
    public async Task Error_has_the_same_body_for_a_client_that_asks_for_html(string method, string route, HttpStatusCode expected)
    {
        using var app = In("Production");
        using var request = new HttpRequestMessage(new HttpMethod(method), route);
        request.Headers.Add("Accept", "text/html");
        if (method == "POST")
            request.Content = new StringContent("{", Encoding.UTF8, "application/json");

        await DetailAsync(await app.CreateClient().SendAsync(request), expected);
    }

    [Fact]
    public async Task Errors_of_the_routing_have_a_body()
    {
        using var app = In("Production");
        var client = app.CreateClient();

        await DetailAsync(await client.GetAsync("/nope"), HttpStatusCode.NotFound);
        await DetailAsync(await client.PostAsync("/analysis/preview", new StringContent("x")), HttpStatusCode.UnsupportedMediaType);
    }
}
