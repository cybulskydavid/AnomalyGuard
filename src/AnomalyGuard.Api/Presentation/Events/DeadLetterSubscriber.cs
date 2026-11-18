using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Events;

/// <summary>
/// Dapr delivery endpoint for both dead-letter topics (subscriptions in infrastructure/dapr/components/
/// subscriptions.yaml). Dapr only moves a message there; without this, nothing would ever read it. Each
/// one is recorded in dead_letters for a person to look at; nothing processes it again.
/// </summary>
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
        HttpRequest request, DeadLetterStore store, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger(typeof(DeadLetterSubscriber));

        // Read as text, not bound: a dead letter is often a message that could not be read in the first place.
        using var reader = new StreamReader(request.Body);
        var (letter, isNew) = await store.RecordAsync(await reader.ReadToEndAsync(cancellationToken), cancellationToken);

        if (isNew)
            logger.LogWarning("Dead letter {EventId} recorded from {Topic}.", letter.EventId, letter.Topic);
        else
            logger.LogInformation("Dead letter {EventId} from {Topic} was already recorded.", letter.EventId, letter.Topic);

        // SUCCESS only once it is stored; if storing fails, the exception (500) makes Dapr deliver it again.
        return TypedResults.Ok(DaprDeliveryStatus.Success);
    }
}
