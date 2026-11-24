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
        var delivery = Identify(await reader.ReadToEndAsync(cancellationToken));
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

    /// <summary>
    /// Topic, source and id from the CloudEvent, each empty when missing (the dead letter is then told apart by
    /// its body). One that cannot be read is shown with a hash of its body as its id.
    /// </summary>
    private static DeadLetterDelivery Identify(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("topic", out var topic) && topic.ValueKind == JsonValueKind.String
                && root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
                return new DeadLetterDelivery(
                    topic.GetString()!,
                    root.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String ? source.GetString()! : "",
                    id.GetString()!,
                    body);
        }
        catch (JsonException)
        {
            // Not even JSON; recorded as it is.
        }

        return new DeadLetterDelivery(
            "(unreadable)", "", "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))), body);
    }
}
