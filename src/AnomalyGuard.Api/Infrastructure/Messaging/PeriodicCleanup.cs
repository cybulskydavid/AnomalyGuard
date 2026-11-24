namespace AnomalyGuard.Api.Infrastructure.Messaging;

/// <summary>
/// The loop of a cleanup running in the background: once at startup and then every <see cref="Interval"/>,
/// each run in a scope of its own, since the cleaners use the scoped DbContext. A failed run is logged and
/// the next one follows at the next interval; shutting down ends the loop.
/// </summary>
/// <remarks>
/// Template method: the loop is <see cref="ExecuteAsync"/>, sealed, so every cleanup gets the same start,
/// error handling and shutdown. A cleanup only says whether it runs, how often, and what one run does.
/// </remarks>
public abstract class PeriodicCleanup(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger logger)
    : BackgroundService
{
    /// <summary>Whether this instance runs the cleanup at all; read once, at startup.</summary>
    protected abstract bool Enabled { get; }

    /// <summary>Time between two runs; read once, at startup.</summary>
    protected abstract TimeSpan Interval { get; }

    /// <summary>One run, with the services of the run's own scope.</summary>
    protected abstract Task RunAsync(IServiceProvider services, CancellationToken cancellationToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
            return;

        var interval = Interval;
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await RunAsync(scope.ServiceProvider, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // E.g. the database is unreachable; what was to be deleted is still there for the next run.
                    logger.LogError(ex, "{Cleanup} failed; trying again in {Interval}.", GetType().Name, interval);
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
