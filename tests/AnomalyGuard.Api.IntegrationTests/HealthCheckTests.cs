using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AnomalyGuard.Api.Infrastructure.Persistence;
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
        var check = new DatabaseHealthCheck("Host=127.0.0.1;Port=1;Database=anomaly_guard;Username=postgres;Password=postgres");

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    [Fact]
    public async Task Database_that_accepts_the_connection_but_does_not_answer_is_unhealthy_within_the_probe_time()
    {
        // Like a paused PostgreSQL: the TCP connection is accepted, the handshake never answered.
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;
        var check = new DatabaseHealthCheck($"Host=127.0.0.1;Port={port};Database=anomaly_guard;Username=postgres;Password=postgres");
        var clock = Stopwatch.StartNew();

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        // The sidecar's probe waits 2.5 s (--app-health-probe-timeout); the check must answer before that.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2.5), $"The check took {clock.Elapsed}.");
    }
}
