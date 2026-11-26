using AnomalyGuard.Api.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Which incoming requests get a trace: the real ones, not the noise around them.</summary>
public sealed class TracingFilterTests
{
    [Theory]
    [InlineData("/transactions")]
    [InlineData("/transactions/01a1f0bb-a27c-78b0-982d-872b32d1c2dc")]
    [InlineData("/analysis/preview")]
    [InlineData("/events/transaction-analyzed")]
    [InlineData("/events/dead-letter")]
    public void Requests_that_matter_are_traced(string path) =>
        Assert.True(DependencyInjection.IsTraced(new PathString(path)));

    [Theory]
    [InlineData("/healthz")]
    [InlineData("/dapr/config")]
    [InlineData("/dapr/subscribe")]
    [InlineData("/swagger")]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger/index.js")]
    [InlineData("/openapi/v1.json")]
    public void Probes_and_the_api_reference_are_not_traced(string path) =>
        Assert.False(DependencyInjection.IsTraced(new PathString(path)));
}
