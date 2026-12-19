using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Infrastructure.Messaging.Outbox;

/// <summary>
/// Background loop that publishes outbox messages: immediately again while a full batch was sent,
/// after <see cref="OutboxOptions.PollingInterval"/> when there was nothing left, and after
/// <see cref="OutboxOptions.RetryDelay"/> when publishing or the database failed.
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.DispatcherEnabled)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var round = await scope.ServiceProvider.GetRequiredService<OutboxPublisher>()
                    .PublishPendingAsync(settings.BatchSize, stoppingToken);

                delay = round.Failed ? settings.RetryDelay
                    : round.Published == settings.BatchSize ? TimeSpan.Zero
                    : settings.PollingInterval;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // E.g. the database is unreachable; the messages are still there for the next round.
                logger.LogError(ex, "Outbox round failed; retrying in {Delay}.", settings.RetryDelay);
                delay = settings.RetryDelay;
            }

            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
