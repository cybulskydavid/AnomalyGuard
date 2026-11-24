using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;

/// <summary>Runs <see cref="DeadLetterCleaner"/> at startup and then every <see cref="DeadLetterOptions.CleanupInterval"/>.</summary>
public sealed class DeadLetterCleanup(
    IServiceScopeFactory scopeFactory,
    IOptions<DeadLetterOptions> options,
    TimeProvider timeProvider,
    ILogger<DeadLetterCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.CleanupEnabled)
            return;

        using var timer = new PeriodicTimer(settings.CleanupInterval, timeProvider);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<DeadLetterCleaner>()
                        .DeleteExpiredAsync(settings.CleanupBatchSize, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // E.g. the database is unreachable; the dead letters are still there for the next run.
                    logger.LogError(ex, "Dead letter cleanup failed; trying again in {Interval}.", settings.CleanupInterval);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}
