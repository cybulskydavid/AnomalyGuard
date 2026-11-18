using System.Net;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>/healthz, which the API's sidecar probes to decide whether to deliver messages.</summary>
public sealed class HealthCheckTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    [Fact]
    public async Task Api_is_healthy_while_the_database_answers()
    {
        var response = await factory.CreateClient().GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Database_that_does_not_answer_makes_the_api_unhealthy()
    {
        // Nothing listens on port 1; the sidecar then stops delivering until the database is back.
        await using var unreachable = new AnomalyGuardDbContext(new DbContextOptionsBuilder<AnomalyGuardDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=anomaly_guard;Username=postgres;Password=postgres;Timeout=2")
            .UseSnakeCaseNamingConvention().Options);

        var result = await new DatabaseHealthCheck(unreachable).CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }
}
