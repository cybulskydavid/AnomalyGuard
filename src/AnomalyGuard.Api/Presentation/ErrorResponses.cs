using System.Text.Json;
using AnomalyGuard.Api.Infrastructure.Serialization;

namespace AnomalyGuard.Api.Presentation;

/// <summary>
/// Gives every error answer a problem details body, the same in every environment and for every Accept header.
/// By default a request that could not be read, an unhandled exception or an unknown route got an empty body
/// outside Development. Only /healthz answers in plain text: it is for probes, which read the status.
/// </summary>
public static class ErrorResponses
{
    public static IServiceCollection AddErrorResponses(this IServiceCollection services)
    {
        // Outside Development an unreadable request is answered with a bare 400 unless it throws.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

        return services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            if (context.Exception is BadHttpRequestException badRequest)
                context.ProblemDetails.Detail = Describe(badRequest);
        }).AddSingleton<IProblemDetailsWriter, AnyClientWriter>();
    }

    /// <summary>
    /// Used when the framework's writer declines because the client's Accept header does not list JSON. The
    /// answer was then empty or plain text, depending on where the error came from; it now gets the same body.
    /// </summary>
    private sealed class AnyClientWriter(IServiceProvider services) : IProblemDetailsWriter
    {
        public bool CanWrite(ProblemDetailsContext context) => true;

        // Looked up here and not injected: this writer is in the same collection.
        public ValueTask WriteAsync(ProblemDetailsContext context) =>
            services.GetServices<IProblemDetailsWriter>().First(writer => writer is not AnyClientWriter).WriteAsync(context);
    }

    public static IApplicationBuilder UseErrorResponses(this IApplicationBuilder app) => app
        .UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
                ? badRequest.StatusCode
                : StatusCodes.Status500InternalServerError,
            // The client's mistake, not an error of the API: not logged as an unhandled exception.
            SuppressDiagnosticsCallback = context => context.Exception is BadHttpRequestException
        })
        .UseStatusCodePages();

    /// <summary>What was wrong with the request, without the names of internal .NET types.</summary>
    private static string Describe(BadHttpRequestException exception) => exception.InnerException switch
    {
        InvalidValueException invalid => $"The value at {invalid.Path} cannot be read. {invalid.Message}",
        JsonException json => $"The body is not valid JSON, or the value at {json.Path ?? "$"} has the wrong type.",
        _ => "The request cannot be read."
    };
}
