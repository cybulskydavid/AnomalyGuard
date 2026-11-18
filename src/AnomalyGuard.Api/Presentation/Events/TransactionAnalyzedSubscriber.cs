using System.Text.Json;
using AnomalyGuard.Api.Application.Analyses.CompleteAnalysis;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Events;

/// <summary>
/// Dapr delivery endpoint for <c>transaction.analyzed.v1</c>. The subscription that routes the topic here
/// is declared in infrastructure/dapr/components/subscriptions.yaml.
/// </summary>
/// <remarks>
/// The response is the acknowledgement Dapr acts on: SUCCESS removes the message, DROP discards a message
/// that can never succeed, and an unhandled exception (500) makes Dapr redeliver it later. SUCCESS is
/// returned only after the analysis is committed.
/// NOT production-secure: the endpoint has no authentication, so whoever reaches the app port can post
/// results. They are still only stored if they match a pinned request.
/// </remarks>
public static class TransactionAnalyzedSubscriber
{
    public const string Route = "/events/transaction-analyzed";

    public static IEndpointRouteBuilder MapEventSubscribers(this IEndpointRouteBuilder app)
    {
        // Called by the sidecar, not by API clients, so it is left out of the OpenAPI document.
        app.MapPost(Route, HandleAsync).ExcludeFromDescription();

        return app;
    }

    private static async Task<Ok<DaprDeliveryStatus>> HandleAsync(
        HttpRequest request,
        CompleteAnalysisHandler handler,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger(typeof(TransactionAnalyzedSubscriber));

        // Read by hand rather than bound as a parameter: a body that fails binding would get a 400, which
        // Dapr treats as "retry", and a malformed message would be redelivered forever. The strict options
        // also reject a message with missing fields instead of filling them with defaults.
        TransactionAnalyzedV1? message;
        try
        {
            var cloudEvent = await JsonSerializer.DeserializeAsync<CloudEvent<TransactionAnalyzedV1>>(
                request.Body, ContractJson.Options, cancellationToken);
            message = cloudEvent?.Data;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Dropping a {Topic} message that is not valid or not complete.", TransactionAnalyzedV1.Topic);
            return TypedResults.Ok(DaprDeliveryStatus.Drop);
        }

        if (message is null)
        {
            logger.LogWarning("Dropping a {Topic} message without data.", TransactionAnalyzedV1.Topic);
            return TypedResults.Ok(DaprDeliveryStatus.Drop);
        }

        var result = await handler.HandleAsync(message, cancellationToken);

        switch (result)
        {
            case CompleteAnalysisResult.Completed:
                logger.LogInformation(
                    "Stored analysis {AnalysisId} of transaction {TransactionId}.", message.AnalysisId, message.TransactionId);
                return TypedResults.Ok(DaprDeliveryStatus.Success);

            case CompleteAnalysisResult.AlreadyCompleted:
                logger.LogInformation(
                    "Analysis {AnalysisId} was already stored; acknowledging the duplicate.", message.AnalysisId);
                return TypedResults.Ok(DaprDeliveryStatus.Success);

            case CompleteAnalysisResult.Rejected rejected:
                logger.LogWarning(
                    "Dropping result {AnalysisId} of transaction {TransactionId}: {Reason}",
                    message.AnalysisId, message.TransactionId, rejected.Reason);
                return TypedResults.Ok(DaprDeliveryStatus.Drop);

            default:
                throw new InvalidOperationException($"Unhandled result {result.GetType().Name}.");
        }
    }

    /// <summary>The CloudEvents 1.0 envelope Dapr wraps every message in; only the payload is needed.</summary>
    private sealed record CloudEvent<T>(T? Data);
}

/// <summary>Body of a Dapr delivery response.</summary>
public sealed record DaprDeliveryStatus(string Status)
{
    public static readonly DaprDeliveryStatus Success = new("SUCCESS");

    public static readonly DaprDeliveryStatus Drop = new("DROP");
}
