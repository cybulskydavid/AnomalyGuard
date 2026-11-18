using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Endpoints.Analysis;

/// <summary>HTTP adapter for the synchronous preview, which scores features through Dapr Service Invocation.</summary>
public static class AnalysisPreviewEndpoints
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
                "and returns its answer directly. Nothing is stored or published. Returns 400 for invalid " +
                "features, 503 when the worker cannot be reached or fails, and 504 when it does not answer in time; " +
                "the request is not queued for later.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout);

        return app;
    }

    private static async Task<Results<Ok<PreviewAnalysisResponse>, ProblemHttpResult>> PreviewAsync(
        PreviewAnalysisRequest request, PreviewAnalysisHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(request, cancellationToken);

        return result switch
        {
            PreviewAnalysisResult.Scored scored => TypedResults.Ok(scored.Response),
            PreviewAnalysisResult.Invalid invalid => TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Invalid features.", detail: invalid.Reason),
            PreviewAnalysisResult.WorkerTimedOut => TypedResults.Problem(
                statusCode: StatusCodes.Status504GatewayTimeout, title: "The analysis worker did not answer in time."),
            PreviewAnalysisResult.WorkerUnavailable unavailable => TypedResults.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable, title: "The analysis worker is unavailable.",
                detail: unavailable.Reason),
            _ => throw new InvalidOperationException($"Unhandled result {result.GetType().Name}.")
        };
    }
}
