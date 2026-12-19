using System.Text;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Net.Http.Headers;

namespace AnomalyGuard.Api.Presentation;

/// <summary>
/// Answers 415 when an endpoint that reads JSON gets a body it could not read as JSON. Routing does so only for
/// another content type: without a Content-Type the preview failed with a 500, and so did both public endpoints
/// with an unknown charset.
/// </summary>
public static class JsonContentType
{
    public static IApplicationBuilder UseJsonContentTypeCheck(this IApplicationBuilder app) => app.Use((context, next) =>
        ReadsJson(context.GetEndpoint()) && !TryPrepare(context.Request)
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status415UnsupportedMediaType,
                detail: "The body must have the Content-Type application/json, and a known charset if it names one.")
                .ExecuteAsync(context)
            : next(context));

    private static bool ReadsJson(Endpoint? endpoint) =>
        endpoint?.Metadata.GetMetadata<IAcceptsMetadata>() is { IsOptional: false } accepts
        && accepts.ContentTypes.Contains("application/json");

    /// <summary>False when the body cannot be read. A charset in quotes, which HTTP allows, loses them: ASP.NET Core would not know it.</summary>
    private static bool TryPrepare(HttpRequest request)
    {
        if (!request.HasJsonContentType() || !MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType))
            return false;

        if (!contentType.Charset.HasValue)
            return true;

        var charset = HeaderUtilities.RemoveQuotes(contentType.Charset);
        try
        {
            Encoding.GetEncoding(charset.Value!);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) // unknown, or refused like utf-7
        {
            return false;
        }

        if (charset != contentType.Charset)
        {
            contentType.Charset = charset;
            request.ContentType = contentType.ToString();
        }

        return true;
    }
}
