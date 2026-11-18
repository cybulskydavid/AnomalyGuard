using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>
/// Healthy while the database answers. The API's sidecar probes /healthz (app health check in
/// compose.yaml) and stops delivering messages while it fails, so results wait in the broker instead of
/// being retried into the dead-letter topic while the database is down.
/// </summary>
internal sealed class DatabaseHealthCheck(AnomalyGuardDbContext dbContext) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // Probed every few seconds: a trace of each probe would bury the real ones.
        using var untraced = SuppressInstrumentationScope.Begin();

        return await dbContext.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The database does not answer.");
    }
}
