using AnomalyGuard.Api.Infrastructure.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The loop both cleanups share: it runs at startup and every interval, survives a failed run and stops cleanly.</summary>
public sealed class PeriodicCleanupTests
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>A cleanup that counts its runs; <see cref="FailingRun"/> throws, as a run with the database down would.</summary>
    private sealed class CountingCleanup(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, bool enabled = true)
        : PeriodicCleanup(scopeFactory, timeProvider, NullLogger.Instance)
    {
        private readonly SemaphoreSlim _ran = new(0);
        private int _runs;

        /// <summary>The run (1, 2, ...) that fails; 0 for none.</summary>
        public int FailingRun { get; init; }

        public int Runs => Volatile.Read(ref _runs);

        protected override bool Enabled => enabled;

        protected override TimeSpan Interval => Every;

        protected override Task RunAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            var run = Interlocked.Increment(ref _runs);
            _ran.Release();
            return run == FailingRun ? Task.FromException(new InvalidOperationException("Simulated failure.")) : Task.CompletedTask;
        }

        /// <summary>Waits for the next run; fails instead of hanging if it never comes.</summary>
        public async Task NextRunAsync() => Assert.True(await _ran.WaitAsync(TimeSpan.FromSeconds(10)), "The cleanup did not run.");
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
        await cleanup.NextRunAsync(); // and still the next run comes, an interval later
        await cleanup.StopAsync(CancellationToken.None);

        Assert.True(cleanup.ExecuteTask!.IsCompletedSuccessfully);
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
