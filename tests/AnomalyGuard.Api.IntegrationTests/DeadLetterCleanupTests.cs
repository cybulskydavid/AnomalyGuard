using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Dead letters are deleted after the retention time (30 days in appsettings.json), in batches.</summary>
public sealed class DeadLetterCleanupTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private async Task<Guid> AddAsync(TimeSpan receivedAgo)
    {
        var letter = DeadLetter.Create(
            "transaction.analyzed.v1", "anomaly-worker", $"cleanup-{Guid.NewGuid()}", "{}"u8.ToArray(), factory.Clock.GetUtcNow() - receivedAgo);
        await factory.WithDbContextAsync(async db =>
        {
            db.DeadLetters.Add(letter);
            return await db.SaveChangesAsync();
        });
        return letter.Id;
    }

    private Task<List<Guid>> LeftAsync() => factory.WithDbContextAsync(db => db.DeadLetters.Select(d => d.Id).ToListAsync());

    [Fact]
    public async Task Only_dead_letters_received_longer_ago_than_the_retention_time_are_deleted()
    {
        var expired = await AddAsync(receivedAgo: TimeSpan.FromDays(31));
        var recent = await AddAsync(receivedAgo: TimeSpan.FromDays(29));

        var deleted = await factory.CleanUpDeadLettersAsync();

        var left = await LeftAsync();
        Assert.Equal(1, deleted);
        Assert.DoesNotContain(expired, left);
        Assert.Contains(recent, left);
    }

    [Fact]
    public async Task Cleanup_goes_on_batch_after_batch_until_nothing_expired_is_left()
    {
        var expired = new List<Guid>();
        for (var i = 0; i < 5; i++)
            expired.Add(await AddAsync(receivedAgo: TimeSpan.FromDays(40)));
        var recent = await AddAsync(receivedAgo: TimeSpan.FromDays(1));

        // Batches of 2, 2 and 1: the cleanup must go on after a full batch and stop after the short one.
        var deleted = await factory.CleanUpDeadLettersAsync(batchSize: 2);

        var left = await LeftAsync();
        Assert.Equal(5, deleted);
        Assert.All(expired, id => Assert.DoesNotContain(id, left));
        Assert.Contains(recent, left);
    }
}
