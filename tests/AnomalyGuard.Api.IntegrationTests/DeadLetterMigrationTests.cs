using System.Text.Json;
using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Upgrading a database that already has the first schema of dead_letters (its rows included).</summary>
public sealed class DeadLetterMigrationTests(MigrationServerFixture server) : IClassFixture<MigrationServerFixture>
{
    private const string FirstSchema = "20261118222928_AddDeadLetters";

    private readonly string _connectionString = server.ConnectionStringToNewDatabase();

    private AnomalyGuardDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AnomalyGuardDbContext>()
        .UseNpgsql(_connectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private static string CloudEvent(string id) => JsonSerializer.Serialize(new
    {
        specversion = "1.0",
        id,
        source = "anomaly-api",
        topic = "transaction.analyzed.v1",
        data = new { unreadable = true }
    });

    [Fact]
    public async Task Upgrade_keeps_the_rows_and_still_recognises_copies_of_them()
    {
        await using (var db = CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(FirstSchema);
            // Two rows as the first version recorded them: a CloudEvent, and a body that was not one.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO dead_letters (id, topic, event_id, body, received_at) VALUES
                  ({Guid.NewGuid()}, 'transaction.analyzed.v1', 'old-event', {CloudEvent("old-event")}, now()),
                  ({Guid.NewGuid()}, '(unreadable)', 'sha256:ABC', 'not json', now())
                """);

            await db.Database.MigrateAsync(); // the first version failed here on a new CREATE TABLE (42P07)
        }

        await using var upgraded = CreateDbContext();
        var rows = await upgraded.DeadLetters.AsNoTracking().OrderBy(d => d.Topic).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal("anomaly-api", Assert.Single(rows, r => r.EventId == "old-event").Source);

        // The keys computed in SQL are the ones the application computes: copies are not stored again.
        var store = new DeadLetterStore(upgraded, TimeProvider.System);
        Assert.False((await store.RecordAsync(CloudEvent("old-event"), CancellationToken.None)).IsNew);
        Assert.False((await store.RecordAsync("not json", CancellationToken.None)).IsNew);
        Assert.True((await store.RecordAsync(CloudEvent("new-event"), CancellationToken.None)).IsNew);
    }
}
