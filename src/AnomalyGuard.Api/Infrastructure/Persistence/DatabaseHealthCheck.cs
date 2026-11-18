using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using OpenTelemetry;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>
/// Healthy while the database answers. The API's sidecar probes /healthz (app health check in
/// compose.yaml) and stops delivering messages while it fails, so results wait in the broker instead of
/// being retried into the dead-letter topic while the database is down.
/// </summary>
/// <remarks>
/// Asks the server over a fresh connection with Npgsql's own time limits, at most about 2 s in all, below
/// the probe's 2.5 s (--app-health-probe-timeout). A pooled connection would be handed out without asking
/// the server. The cancellation token alone is no limit: opening a connection does not observe it, and
/// with a database that accepts the connection but does not answer (paused), a check through EF Core's
/// CanConnectAsync took 45 s (measured).
/// </remarks>
/// <param name="connectionString">The configured one: a DbContext's would lack the password once a connection was opened.</param>
internal sealed class DatabaseHealthCheck(string connectionString) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // Probed every few seconds: a trace of each probe would bury the real ones.
        using var untraced = SuppressInstrumentationScope.Begin();

        var limited = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            Timeout = 1,        // seconds to open the connection, handshake included
            CommandTimeout = 1  // seconds for the query
        }.ConnectionString;

        try
        {
            await using var connection = new NpgsqlConnection(limited);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("The database does not answer.", ex);
        }
    }
}
