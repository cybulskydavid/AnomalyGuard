using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Published outbox messages are deleted after the retention time (7 days in appsettings.json); unsent ones never.</summary>
public sealed class OutboxCleanupTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private async Task<Guid> AddAsync(TimeSpan createdAgo, TimeSpan? publishedAgo)
    {
        var now = factory.Clock.GetUtcNow();
        var message = OutboxMessage.Create("test.topic", "{}", now - createdAgo);
        if (publishedAgo is { } ago)
            message.MarkPublished(now - ago);
        await factory.WithDbContextAsync(async db =>
        {
            db.OutboxMessages.Add(message);
            return await db.SaveChangesAsync();
        });
        return message.Id;
    }

    [Fact]
    public async Task Only_messages_published_longer_ago_than_the_retention_time_are_deleted()
    {
        var expired = await AddAsync(createdAgo: TimeSpan.FromDays(9), publishedAgo: TimeSpan.FromDays(8));
        var recent = await AddAsync(createdAgo: TimeSpan.FromDays(7), publishedAgo: TimeSpan.FromDays(6));
        var unsent = await AddAsync(createdAgo: TimeSpan.FromDays(30), publishedAgo: null); // still has to go out

        var deleted = await factory.CleanUpOutboxAsync();

        var left = await factory.WithDbContextAsync(db => db.OutboxMessages.Select(m => m.Id).ToListAsync());
        Assert.Equal(1, deleted);
        Assert.DoesNotContain(expired, left);
        Assert.Contains(recent, left);
        Assert.Contains(unsent, left);
    }

    [Fact]
    public async Task Cleanup_with_nothing_expired_deletes_nothing()
    {
        await AddAsync(createdAgo: TimeSpan.FromHours(2), publishedAgo: TimeSpan.FromHours(1));

        Assert.Equal(0, await factory.CleanUpOutboxAsync());
    }

    [Fact]
    public async Task Cleanup_goes_on_batch_after_batch_until_nothing_expired_is_left()
    {
        var expired = new List<Guid>();
        for (var i = 0; i < 5; i++)
            expired.Add(await AddAsync(createdAgo: TimeSpan.FromDays(10), publishedAgo: TimeSpan.FromDays(9)));
        var recent = await AddAsync(createdAgo: TimeSpan.FromDays(2), publishedAgo: TimeSpan.FromDays(1));
        var unsent = await AddAsync(createdAgo: TimeSpan.FromDays(30), publishedAgo: null);

        // Batches of 2, 2 and 1: the cleanup must go on after a full batch and stop after the short one.
        var deleted = await factory.CleanUpOutboxAsync(batchSize: 2);

        var left = await factory.WithDbContextAsync(db => db.OutboxMessages.Select(m => m.Id).ToListAsync());
        Assert.Equal(5, deleted);
        Assert.All(expired, id => Assert.DoesNotContain(id, left));
        Assert.Contains(recent, left);
        Assert.Contains(unsent, left);
    }
}
