using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Presentation.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The API records what Dapr moves to the dead-letter topics, once per message.</summary>
public sealed class DeadLetterTests(AnomalyGuardApiFactory factory) : IClassFixture<AnomalyGuardApiFactory>
{
    private async Task<string> DeliverAsync(string body)
    {
        var response = await factory.CreateClient().PostAsync(
            DeadLetterSubscriber.Route, new StringContent(body, Encoding.UTF8, "application/cloudevents+json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString()!;
    }

    private static string CloudEvent(string id, string source = "anomaly-worker") => JsonSerializer.Serialize(new
    {
        specversion = "1.0",
        id,
        type = "com.dapr.event.sent",
        source,
        topic = "transaction.analysis-requested.v1", // Dapr keeps the original topic when it moves a message
        pubsubname = "eventbus",
        datacontenttype = "application/json",
        data = new { unreadable = true }
    });

    [Fact]
    public async Task Dead_letter_is_recorded_once_however_often_it_is_delivered()
    {
        var id = $"dead-{Guid.NewGuid()}";

        Assert.Equal("SUCCESS", await DeliverAsync(CloudEvent(id)));
        Assert.Equal("SUCCESS", await DeliverAsync(CloudEvent(id))); // at least once: the same message again

        var rows = await factory.WithDbContextAsync(db => db.DeadLetters.Where(d => d.EventId == id).ToListAsync());
        var row = Assert.Single(rows);
        Assert.Equal("transaction.analysis-requested.v1", row.Topic);
        Assert.Contains("\"unreadable\":true", row.Body);
    }

    [Fact]
    public async Task Copies_delivered_at_the_same_time_are_recorded_once_and_all_acknowledged()
    {
        var id = $"concurrent-{Guid.NewGuid()}";

        // The unique index decides inside the INSERT, so no copy fails, however they interleave.
        var statuses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => DeliverAsync(CloudEvent(id))));

        Assert.All(statuses, status => Assert.Equal("SUCCESS", status));
        Assert.Equal(1, await RowsWithIdPrefixAsync(id));
    }

    [Fact]
    public async Task A_copy_leaves_nothing_behind_for_the_next_dead_letter()
    {
        // Through one store and one DbContext: a copy must leave nothing that the next record would trip over.
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IDeadLetterStore>();
        var copied = Delivery($"copied-{Guid.NewGuid()}");

        Assert.True(await store.RecordAsync(copied, CancellationToken.None));
        Assert.False(await store.RecordAsync(copied, CancellationToken.None));
        Assert.True(await store.RecordAsync(Delivery($"next-{Guid.NewGuid()}"), CancellationToken.None));
    }

    private static DeadLetterDelivery Delivery(string id) =>
        new("transaction.analysis-requested.v1", "anomaly-worker", id, CloudEvent(id));

    private Task<int> RowsWithIdPrefixAsync(string prefix) =>
        factory.WithDbContextAsync(db => db.DeadLetters.CountAsync(d => d.EventId.StartsWith(prefix)));

    [Fact]
    public async Task Ids_that_differ_only_after_200_characters_are_two_dead_letters()
    {
        var prefix = $"long-{Guid.NewGuid()}-".PadRight(200, 'x');

        await DeliverAsync(CloudEvent(prefix + "first"));
        await DeliverAsync(CloudEvent(prefix + "second"));

        Assert.Equal(2, await RowsWithIdPrefixAsync(prefix));
    }

    [Fact]
    public async Task The_same_id_from_two_sources_is_two_dead_letters()
    {
        // CloudEvents: source and id together identify an event; the same id may come from another source.
        var id = $"shared-{Guid.NewGuid()}";

        await DeliverAsync(CloudEvent(id, source: "anomaly-worker"));
        await DeliverAsync(CloudEvent(id, source: "anomaly-api"));

        Assert.Equal(2, await RowsWithIdPrefixAsync(id));
    }

    private static string CloudEventWithoutSource(string id, string reason) => JsonSerializer.Serialize(new
    {
        specversion = "1.0",
        id,
        topic = "transaction.analyzed.v1",
        data = new { reason }
    });

    [Fact]
    public async Task Messages_without_a_source_are_told_apart_by_their_content()
    {
        // Without a source there is no identity to go by: the same topic and id with another content is
        // another message, the same content again is a copy.
        var id = $"no-source-{Guid.NewGuid()}";

        await DeliverAsync(CloudEventWithoutSource(id, "first"));
        await DeliverAsync(CloudEventWithoutSource(id, "second"));
        await DeliverAsync(CloudEventWithoutSource(id, "second"));

        Assert.Equal(2, await RowsWithIdPrefixAsync(id));
    }

    [Fact]
    public async Task Body_that_is_not_a_cloud_event_is_recorded_as_it_is()
    {
        var body = $"not json {Guid.NewGuid()}";

        Assert.Equal("SUCCESS", await DeliverAsync(body));

        var row = await factory.WithDbContextAsync(db => db.DeadLetters.SingleAsync(d => d.Body == body));
        Assert.Equal("(unreadable)", row.Topic);
        Assert.StartsWith("sha256:", row.EventId);
    }
}
