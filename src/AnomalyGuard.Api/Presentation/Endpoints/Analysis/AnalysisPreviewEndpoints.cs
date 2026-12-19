using System.Text.Json;
using System.Text.RegularExpressions;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using AnomalyGuard.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Endpoints.Analysis;

/// <summary>HTTP adapter for the synchronous preview, which scores features through Dapr Service Invocation.</summary>
public static partial class AnalysisPreviewEndpoints
{
    /// <summary>Maps POST /analysis/preview.</summary>
    public static IEndpointRouteBuilder MapAnalysisPreviewEndpoints(this IEndpointRouteBuilder app)
    {
        // No tenant header: the preview reads and writes no account data. NOT production-secure either
        // way: it is an open endpoint in front of an internal service.
        app.MapPost("/analysis/preview", PreviewAsync)
            .WithTags("Analysis")
            .WithSummary("Score features without registering anything")
            .WithDescription(
                "Asks the worker, through Dapr Service Invocation, how rules-v0 would score the given features " +
                "and returns its answer directly. Nothing is stored or published. Every feature is required; " +
                "the profile may be left out (cold start). Returns 400 for missing or invalid features, 503 when " +
                "the worker cannot be reached, fails or gives an answer that cannot be used, and 504 when it " +
                "does not answer in time; the request is not queued for later.")
            // Documents the body, and makes routing answer 415 to any other content type
            // before the handler runs.
            .Accepts<PreviewAnalysisRequest>("application/json")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        return app;
    }

    private static async Task<Results<Ok<PreviewAnalysisResponse>, ProblemHttpResult>> PreviewAsync(
        HttpRequest httpRequest, PreviewAnalysisHandler handler, CancellationToken cancellationToken)
    {
        // Read by hand with the strict contract options rather than bound as a parameter: binding fills a
        // missing feature with its default, so a request without "isNewMerchant" would be scored as a known
        // merchant, and one without "transactionsLast5Minutes" as having no recent transactions.
        PreviewAnalysisRequest? request;
        try
        {
            request = await httpRequest.ReadFromJsonAsync<PreviewAnalysisRequest>(ContractJson.Options, cancellationToken);
        }
        catch (JsonException ex)
        {
            return InvalidFeatures(Describe(ex));
        }

        if (request is null)
            return InvalidFeatures("The body must be a JSON object.");

        var result = await handler.HandleAsync(request, cancellationToken);

        return result switch
        {
            PreviewAnalysisResult.Scored scored => TypedResults.Ok(scored.Response),
            PreviewAnalysisResult.Invalid invalid => InvalidFeatures(invalid.Reason),
            PreviewAnalysisResult.WorkerTimedOut => TypedResults.Problem(
                statusCode: StatusCodes.Status504GatewayTimeout, title: "The analysis worker did not answer in time."),
            PreviewAnalysisResult.WorkerUnavailable unavailable => TypedResults.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable, title: "The analysis worker is unavailable.",
                detail: unavailable.Reason),
            _ => throw new InvalidOperationException($"Unhandled result {result.GetType().Name}.")
        };
    }

    private static ProblemHttpResult InvalidFeatures(string reason) =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid features.", detail: reason);

    /// <summary>
    /// The JSON path and, for missing features, their names; for an amount also what is wrong with it.
    /// System.Text.Json's own message is not passed on: it names internal .NET types. If its wording ever
    /// changes, only the names are lost, not the path.
    /// </summary>
    private static string Describe(JsonException ex)
    {
        var path = ex.Path ?? "$";
        if (ex is InvalidValueException)
            return $"The value at {path} cannot be read. {ex.Message}";

        return MissingProperties().Match(ex.Message) is { Success: true } missing
            ? $"Required features are missing at {path}: {missing.Groups["names"].Value}."
            : $"The value at {path} is missing or has the wrong type.";
    }

    [GeneratedRegex("missing required properties including: (?<names>.+)\\.$")]
    private static partial Regex MissingProperties();
}
