namespace AnomalyGuard.Api.Infrastructure.Messaging;

/// <summary>
/// The loop of a cleanup running in the background: once at startup and then every <see cref="Interval"/>,
/// each run in a scope of its own, since the cleaners use the scoped DbContext. A failed run is logged and
/// tried again after <see cref="RetryDelay"/>, then twice as late after every further failure, up to the
/// interval; the first run that succeeds brings the interval back. Shutting down ends the loop.
/// </summary>
/// <remarks>
/// Template method: the loop is <see cref="ExecuteAsync"/>, sealed, so every cleanup gets the same start,
/// error handling and shutdown. A cleanup only says whether it runs, how often, how soon it tries again
/// after a failure, and what one run does.
/// </remarks>
public abstract class PeriodicCleanup(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger logger)
    : BackgroundService
{
    /// <summary>Whether this instance runs the cleanup at all; read once, at startup.</summary>
    protected abstract bool Enabled { get; }

    /// <summary>Time between two runs; read once, at startup.</summary>
    protected abstract TimeSpan Interval { get; }

    /// <summary>
    /// Wait before trying a failed run again; it doubles after every further failure, up to <see cref="Interval"/>.
    /// Read once, at startup.
    /// </summary>
    protected abstract TimeSpan RetryDelay { get; }

    /// <summary>One run, with the services of the run's own scope.</summary>
    protected abstract Task RunAsync(IServiceProvider services, CancellationToken cancellationToken);

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
            return;

        var interval = Interval;
        var retryDelay = RetryDelay;
        var retry = TimeSpan.Zero; // the wait after the latest failure; zero while the runs succeed
        using var timer = new PeriodicTimer(interval, timeProvider);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await RunAsync(scope.ServiceProvider, stoppingToken);

                    if (retry != TimeSpan.Zero)
                    {
                        // It works again: back to the interval, counted from now.
                        retry = TimeSpan.Zero;
                        timer.Period = interval;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // E.g. the database is unreachable, or not up yet at startup; what was to be deleted is still
                    // there. Tried again soon rather than an interval later, and less often while it keeps failing.
                    // A run that took longer than the wait leaves a tick pending, so the next try then follows at once.
                    retry = NextRetry(retry, retryDelay, interval);
                    timer.Period = retry;
                    logger.LogError(ex, "{Cleanup} failed; trying again in {Delay}.", GetType().Name, retry);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>
    /// The wait before the next try after a failure: <paramref name="retryDelay"/> after the first one
    /// (<paramref name="previous"/> is zero), then twice the previous wait, but never more than <paramref name="interval"/>.
    /// </summary>
    internal static TimeSpan NextRetry(TimeSpan previous, TimeSpan retryDelay, TimeSpan interval)
    {
        var next = previous == TimeSpan.Zero ? retryDelay : previous * 2;
        return next < interval ? next : interval;
    }
}
