using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Runs <see cref="OutboxCleaner"/> at startup and then every <see cref="OutboxOptions.CleanupInterval"/>.</summary>
public sealed class OutboxCleanup(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxCleanup> logger) : PeriodicCleanup(scopeFactory, timeProvider, logger)
{
    protected override bool Enabled => options.Value.DispatcherEnabled;

    protected override TimeSpan Interval => options.Value.CleanupInterval;

    protected override TimeSpan RetryDelay => options.Value.RetryDelay;

    protected override Task RunAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<OutboxCleaner>().DeleteExpiredAsync(options.Value.CleanupBatchSize, cancellationToken);
}
