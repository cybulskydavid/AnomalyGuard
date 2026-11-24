using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Runs <see cref="DeadLetterCleaner"/> at startup and then every <see cref="DeadLetterOptions.CleanupInterval"/>.</summary>
public sealed class DeadLetterCleanup(
    IServiceScopeFactory scopeFactory,
    IOptions<DeadLetterOptions> options,
    TimeProvider timeProvider,
    ILogger<DeadLetterCleanup> logger) : PeriodicCleanup(scopeFactory, timeProvider, logger)
{
    protected override bool Enabled => options.Value.CleanupEnabled;

    protected override TimeSpan Interval => options.Value.CleanupInterval;

    protected override TimeSpan RetryDelay => options.Value.RetryDelay;

    protected override Task RunAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<DeadLetterCleaner>().DeleteExpiredAsync(options.Value.CleanupBatchSize, cancellationToken);
}
