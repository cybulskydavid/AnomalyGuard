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
        new("transaction.analysis-requested.v1", "anomaly-worker", id, Encoding.UTF8.GetBytes(CloudEvent(id)));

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
        Assert.Equal("", row.EventId);
    }

    /// <summary>
    /// What the sidecar delivers with rawPayload (subscriptions.yaml): the original bytes in a CloudEvent of its
    /// own, with the dead-letter topic and a fresh id on every delivery (measured with Dapr 1.19).
    /// </summary>
    private static string FromSidecar(byte[] original, string topic = "transaction.analyzed.v1") => JsonSerializer.Serialize(new
    {
        data_base64 = Convert.ToBase64String(original),
        datacontenttype = "application/octet-stream",
        id = Guid.NewGuid().ToString(),
        pubsubname = "eventbus",
        source = "Dapr",
        specversion = "1.0",
        topic = topic + ".deadletter",
        type = "com.dapr.event.sent"
    });

    [Fact]
    public async Task Dead_letter_from_the_sidecar_is_unwrapped_and_its_redelivery_is_a_copy()
    {
        var id = $"wrapped-{Guid.NewGuid()}";
        var original = CloudEvent(id);

        Assert.Equal("SUCCESS", await DeliverAsync(FromSidecar(Encoding.UTF8.GetBytes(original))));
        Assert.Equal("SUCCESS", await DeliverAsync(FromSidecar(Encoding.UTF8.GetBytes(original)))); // another wrapper id

        var row = Assert.Single(await factory.WithDbContextAsync(db => db.DeadLetters.Where(d => d.EventId == id).ToListAsync()));
        Assert.Equal("transaction.analysis-requested.v1", row.Topic); // the original topic, not the dead-letter one
        Assert.Equal("anomaly-worker", row.Source);
        Assert.Equal(original, row.Body);
    }

    [Fact]
    public async Task Envelope_that_cannot_be_read_is_recorded_from_the_sidecars_wrapper()
    {
        // The case rawPayload is for: without it the sidecar could not read the envelope and never called the API.
        var original = $$"""{"specversion":"1.0","id":"broken-{{Guid.NewGuid()}}","data":{oops""";

        Assert.Equal("SUCCESS", await DeliverAsync(FromSidecar(Encoding.UTF8.GetBytes(original))));

        var row = await factory.WithDbContextAsync(db => db.DeadLetters.SingleAsync(d => d.Body == original));
        Assert.Equal("transaction.analyzed.v1", row.Topic); // from the sidecar's envelope
        Assert.Equal("", row.EventId);
    }

    private Task<int> RowsWithBodyContainingAsync(string marker) =>
        factory.WithDbContextAsync(db => db.DeadLetters.CountAsync(d => d.Body.Contains(marker)));

    [Fact]
    public async Task The_same_unreadable_body_on_two_topics_is_two_dead_letters()
    {
        var marker = Guid.NewGuid().ToString();
        var original = Encoding.UTF8.GetBytes($$"""{"id":"{{marker}}","data":{oops""");

        await DeliverAsync(FromSidecar(original, "transaction.analyzed.v1"));
        await DeliverAsync(FromSidecar(original, "transaction.analysis-requested.v1"));
        await DeliverAsync(FromSidecar(original, "transaction.analyzed.v1")); // a copy

        Assert.Equal(2, await RowsWithBodyContainingAsync(marker));
    }

    [Fact]
    public async Task Empty_topic_gives_way_to_the_topic_the_message_was_published_to()
    {
        // Readable, but its topic says nothing: on two topics it is still two dead letters, each under its own.
        var marker = Guid.NewGuid().ToString();
        var original = Encoding.UTF8.GetBytes($$$"""{"specversion":"1.0","topic":"","id":"{{{marker}}}","data":{}}""");

        await DeliverAsync(FromSidecar(original, "transaction.analyzed.v1"));
        await DeliverAsync(FromSidecar(original, "transaction.analysis-requested.v1"));
        await DeliverAsync(FromSidecar(original, "transaction.analyzed.v1")); // a copy

        var topics = await factory.WithDbContextAsync(db =>
            db.DeadLetters.Where(d => d.EventId == marker).Select(d => d.Topic).OrderBy(t => t).ToListAsync());
        string[] expected = ["transaction.analysis-requested.v1", "transaction.analyzed.v1"];
        Assert.Equal(expected, topics);
    }

    [Fact]
    public async Task Bodies_whose_text_comes_out_the_same_are_two_dead_letters()
    {
        // A NUL is stored as U+FFFD, so as text these two are equal; their bytes are not.
        var marker = Guid.NewGuid().ToString();

        await DeliverAsync(FromSidecar(Encoding.UTF8.GetBytes($"binary {marker} \0")));
        await DeliverAsync(FromSidecar(Encoding.UTF8.GetBytes($"binary {marker} \uFFFD")));

        Assert.Equal(2, await RowsWithBodyContainingAsync(marker));
    }

    [Fact]
    public async Task Id_that_cannot_be_decoded_is_recorded_without_one()
    {
        // A lone surrogate: JSON accepts the escape, but .NET cannot turn it into a string.
        var marker = Guid.NewGuid().ToString();
        var body = $$"""{"specversion":"1.0","id":"{{marker}}\ud800","source":"e2e","topic":"transaction.analyzed.v1"}""";

        Assert.Equal("SUCCESS", await DeliverAsync(body));

        var row = await factory.WithDbContextAsync(db => db.DeadLetters.SingleAsync(d => d.Body.Contains(marker)));
        Assert.Equal("(unreadable)", row.Topic);
        Assert.Equal("", row.EventId);
    }

    [Fact]
    public async Task Nul_in_the_id_is_stored_replaced_and_still_tells_two_ids_apart()
    {
        // JSON may escape a NUL (\u0000); read, it is a character PostgreSQL's text cannot hold.
        var marker = Guid.NewGuid().ToString();

        Assert.Equal("SUCCESS", await DeliverAsync(CloudEvent($"nul-{marker}\u0000")));
        Assert.Equal("SUCCESS", await DeliverAsync(CloudEvent($"nul-{marker}\uFFFD"))); // the same text once stored

        var rows = await factory.WithDbContextAsync(db => db.DeadLetters.Where(d => d.EventId == $"nul-{marker}\uFFFD").ToListAsync());
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row => Assert.Equal("transaction.analysis-requested.v1", row.Topic));
    }

    [Fact]
    public async Task Nul_byte_in_the_original_is_stored_replaced()
    {
        var marker = Guid.NewGuid().ToString();
        var original = Encoding.UTF8.GetBytes($"binary {marker} \0 end");

        Assert.Equal("SUCCESS", await DeliverAsync(FromSidecar(original)));

        var row = await factory.WithDbContextAsync(db => db.DeadLetters.SingleAsync(d => d.Body.Contains(marker)));
        Assert.Equal($"binary {marker} \uFFFD end", row.Body);
    }
}
