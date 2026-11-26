using AnomalyGuard.Api.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// The loop both cleanups share: it runs at startup and every interval, tries a failed run again soon and less
/// often while it keeps failing, and stops cleanly.
/// </summary>
public sealed class PeriodicCleanupTests
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(1);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    /// <summary>A cleanup that counts its runs; <see cref="FailingRun"/> throws, as a run with the database down would.</summary>
    private sealed class CountingCleanup(
        IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger? logger = null, bool enabled = true)
        : PeriodicCleanup(scopeFactory, timeProvider, logger ?? NullLogger.Instance)
    {
        private readonly SemaphoreSlim _ran = new(0);
        private int _runs;

        /// <summary>The run (1, 2, ...) that fails; 0 for none.</summary>
        public int FailingRun { get; init; }

        public int Runs => Volatile.Read(ref _runs);

        protected override bool Enabled => enabled;

        protected override TimeSpan Interval => Every;

        protected override TimeSpan RetryDelay => RetryAfter;

        protected override Task RunAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            var run = Interlocked.Increment(ref _runs);
            _ran.Release();
            return run == FailingRun ? Task.FromException(new InvalidOperationException("Simulated failure.")) : Task.CompletedTask;
        }

        /// <summary>Waits for the next run; fails instead of hanging if it never comes.</summary>
        public async Task NextRunAsync() => Assert.True(await _ran.WaitAsync(TimeSpan.FromSeconds(10)), "The cleanup did not run.");
    }

    /// <summary>Signals each failure the loop logs; the loop logs one once the next try is scheduled.</summary>
    private sealed class FailureLog : ILogger
    {
        private readonly SemaphoreSlim _logged = new(0);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
                _logged.Release();
        }

        public async Task NextAsync() => Assert.True(await _logged.WaitAsync(TimeSpan.FromSeconds(10)), "No failure was logged.");
    }

    [Fact]
    public async Task Runs_at_startup_and_then_every_interval()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var clock = new FakeTimeProvider();
        using var cleanup = new CountingCleanup(services.GetRequiredService<IServiceScopeFactory>(), clock);

        await cleanup.StartAsync(CancellationToken.None);
        await cleanup.NextRunAsync(); // at startup, without waiting for the interval
        clock.Advance(Every);
        await cleanup.NextRunAsync();
        await cleanup.StopAsync(CancellationToken.None);

        Assert.Equal(2, cleanup.Runs);
        Assert.True(cleanup.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_failed_run_does_not_stop_the_next_ones()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var clock = new FakeTimeProvider();
        using var cleanup = new CountingCleanup(services.GetRequiredService<IServiceScopeFactory>(), clock) { FailingRun = 1 };

        await cleanup.StartAsync(CancellationToken.None);
        await cleanup.NextRunAsync(); // fails
        clock.Advance(Every);
        await cleanup.NextRunAsync(); // and still the next run comes
        await cleanup.StopAsync(CancellationToken.None);

        Assert.True(cleanup.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task A_failed_run_is_tried_again_after_the_retry_delay_not_the_interval()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var clock = new FakeTimeProvider();
        var failures = new FailureLog();
        using var cleanup = new CountingCleanup(services.GetRequiredService<IServiceScopeFactory>(), clock, failures) { FailingRun = 1 };

        await cleanup.StartAsync(CancellationToken.None);
        await cleanup.NextRunAsync(); // e.g. the database was not up yet at startup
        await failures.NextAsync();   // the next try is scheduled
        clock.Advance(RetryAfter);    // a minute, not the hour of the interval
        await cleanup.NextRunAsync();
        await cleanup.StopAsync(CancellationToken.None);

        Assert.Equal(2, cleanup.Runs);
    }

    [Fact]
    public void Retries_back_off_from_the_retry_delay_up_to_the_interval()
    {
        var waits = new List<double>();
        var wait = TimeSpan.Zero;
        for (var failure = 1; failure <= 9; failure++)
        {
            wait = PeriodicCleanup.NextRetry(wait, RetryAfter, Every);
            waits.Add(wait.TotalMinutes);
        }

        double[] expected = [1, 2, 4, 8, 16, 32, 60, 60, 60];
        Assert.Equal(expected, waits);
    }

    [Fact]
    public async Task Disabled_cleanup_never_runs()
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var cleanup = new CountingCleanup(services.GetRequiredService<IServiceScopeFactory>(), new FakeTimeProvider(), enabled: false);

        await cleanup.StartAsync(CancellationToken.None);
        await cleanup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, cleanup.Runs);
    }
}
