using System.Security.Cryptography;
using System.Text;
using AnomalyGuard.Api.Infrastructure.Messaging;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Presentation.Events;

/// <summary>
/// Admits only calls from the app's own Dapr sidecar. The sidecar adds the dapr-api-token header, with
/// the token set as its APP_API_TOKEN, to every call it makes to the app. Dapr only sends the token; the
/// app has to check it. Without the check, anyone who reaches the API could post a forged analysis
/// result to an event endpoint.
/// </summary>
public static class DaprAppToken
{
    public const string HeaderName = "dapr-api-token";

    public static TBuilder RequireDaprAppToken<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var expected = context.HttpContext.RequestServices.GetRequiredService<IOptions<DaprOptions>>().Value.AppApiToken;
            if (string.IsNullOrEmpty(expected))
                return await next(context); // not configured: see DaprOptions.AppApiToken

            // Constant-time comparison, so the response time does not reveal how much of a guess matched.
            var actual = context.HttpContext.Request.Headers[HeaderName].ToString();
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected))
                ? await next(context)
                : TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Only the Dapr sidecar may call this endpoint.");
        });
}
