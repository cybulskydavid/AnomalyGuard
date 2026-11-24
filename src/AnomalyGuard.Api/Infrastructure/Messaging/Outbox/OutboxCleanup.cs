using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>Runs <see cref="OutboxCleaner"/> at startup and then every <see cref="OutboxOptions.CleanupInterval"/>.</summary>
public sealed class OutboxCleanup(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.DispatcherEnabled)
            return;

        using var timer = new PeriodicTimer(settings.CleanupInterval, timeProvider);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<OutboxCleaner>()
                        .DeleteExpiredAsync(settings.CleanupBatchSize, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // E.g. the database is unreachable; the messages are still there for the next run.
                    logger.LogError(ex, "Outbox cleanup failed; trying again in {Interval}.", settings.CleanupInterval);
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
