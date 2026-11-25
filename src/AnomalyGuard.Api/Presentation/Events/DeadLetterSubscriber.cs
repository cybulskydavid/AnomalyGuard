using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AnomalyGuard.Api.Application.Abstractions.Messaging;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Events;

/// <summary>
/// Dapr delivery endpoint for both dead-letter topics (subscriptions in infrastructure/dapr/components/
/// subscriptions.yaml). Dapr only moves a message there; without this, nothing would ever read it. Each
/// one is recorded in dead_letters for a person to look at; nothing processes it again.
/// </summary>
/// <remarks>
/// Reading the CloudEvent is this adapter's part, as for <see cref="TransactionAnalyzedSubscriber"/>: Dapr's
/// envelope is a detail of the transport. The store behind <see cref="IDeadLetterStore"/> only records what
/// it is given.
/// </remarks>
public static class DeadLetterSubscriber
{
    public const string Route = "/events/dead-letter";

    public static IEndpointRouteBuilder MapDeadLetterSubscriber(this IEndpointRouteBuilder app)
    {
        // Called by the sidecar, not by API clients, so it is left out of the OpenAPI document.
        app.MapPost(Route, HandleAsync).RequireDaprAppToken().ExcludeFromDescription();
        return app;
    }

    private static async Task<Ok<DaprDeliveryStatus>> HandleAsync(
        HttpRequest request, IDeadLetterStore store, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger(typeof(DeadLetterSubscriber));

        // Read as text, not bound: a dead letter is often a message that could not be read in the first place.
        using var reader = new StreamReader(request.Body);
        var delivery = Identify(Unwrap(await reader.ReadToEndAsync(cancellationToken)));
        var isNew = await store.RecordAsync(delivery, cancellationToken);

        if (isNew)
            logger.LogWarning("Dead letter {EventId} recorded from {Topic}.", delivery.EventId, delivery.Topic);
        else
            logger.LogInformation("Dead letter {EventId} from {Topic} was already recorded.", delivery.EventId, delivery.Topic);

        // SUCCESS once it is stored, by this delivery or an earlier one: a copy is acknowledged, not dropped
        // (DROP would report it as a rejected message). If storing fails, the exception (500) makes Dapr
        // deliver it again.
        return TypedResults.Ok(DaprDeliveryStatus.Success);
    }

    private const string DeadLetterSuffix = ".deadletter";

    /// <summary>The dead letter as it was published: its bytes, and the topic it was published to when known.</summary>
    /// <param name="Topic">From the sidecar's envelope; null for a body posted directly.</param>
    private sealed record Original(byte[] Bytes, string? Topic);

    /// <summary>
    /// The subscriptions use rawPayload (subscriptions.yaml), so the sidecar does not have to read the envelope,
    /// which may be what failed; it wraps the original bytes in a CloudEvent of its own instead, with the
    /// dead-letter topic and a fresh id. Without the unwrapping each delivery would look like a new message. A
    /// body that is no such wrapper, e.g. posted directly, is taken as it is.
    /// </summary>
    private static Original Unwrap(string delivered)
    {
        try
        {
            using var document = JsonDocument.Parse(delivered);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("topic", out var topic) && topic.ValueKind == JsonValueKind.String
                && topic.GetString() is { } deadLetterTopic && deadLetterTopic.EndsWith(DeadLetterSuffix, StringComparison.Ordinal)
                && root.TryGetProperty("data_base64", out var data) && data.ValueKind == JsonValueKind.String
                && data.TryGetBytesFromBase64(out var bytes))
                return new Original(bytes, deadLetterTopic[..^DeadLetterSuffix.Length]);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not a wrapper; taken as it is.
        }

        return new Original(Encoding.UTF8.GetBytes(delivered), null);
    }

    /// <summary>
    /// Topic, source and id from the CloudEvent, each empty when missing (the dead letter is then told apart by
    /// its body). One whose identity cannot be read is recorded under the topic it was published to, or
    /// "(unreadable)" when that is not known, with a hash of its original bytes as its id: not of its text,
    /// which may have lost the difference between two messages (see <see cref="Storable"/>). That covers a body
    /// that is not JSON, a string JSON accepts but .NET cannot decode (a lone surrogate, which GetString
    /// rejects), and a NUL character, escaped as \u0000, which PostgreSQL's text cannot hold.
    /// </summary>
    private static DeadLetterDelivery Identify(Original original)
    {
        var body = Storable(Encoding.UTF8.GetString(original.Bytes));
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("topic", out var topic) && topic.ValueKind == JsonValueKind.String
                && root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            {
                var source = root.TryGetProperty("source", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()!
                    : "";
                var delivery = new DeadLetterDelivery(topic.GetString()!, source, id.GetString()!, body);
                if (!(delivery.Topic + delivery.Source + delivery.EventId).Contains('\0'))
                    return delivery;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not even JSON, or a string that cannot be decoded; recorded as it is.
        }

        return new DeadLetterDelivery(
            original.Topic ?? "(unreadable)", "", "sha256:" + Convert.ToHexStringLower(SHA256.HashData(original.Bytes)), body);
    }

    /// <summary>
    /// The text with any NUL character replaced (U+FFFD): PostgreSQL's text cannot hold one, and the insert would
    /// fail on every redelivery. Bytes that are not UTF-8 are replaced the same way when the text is decoded.
    /// </summary>
    private static string Storable(string text) => text.Contains('\0') ? text.Replace('\0', '\uFFFD') : text;
}
