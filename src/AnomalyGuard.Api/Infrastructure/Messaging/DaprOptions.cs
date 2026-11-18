using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.Messaging;

/// <summary>Connection to the local Dapr sidecar; section "Dapr" of the configuration.</summary>
public sealed class DaprOptions
{
    public const string SectionName = "Dapr";

    /// <summary>
    /// HTTP API of the app's own sidecar. It shares the app's network namespace, so this is a localhost
    /// address in every setup; the broker's address is only known to the sidecar.
    /// </summary>
    [Required]
    public Uri HttpEndpoint { get; init; } = null!;

    /// <summary>Name of the Dapr pub/sub component (metadata.name in infrastructure/dapr/components/pubsub.yaml).</summary>
    [Required]
    public string PubSubName { get; init; } = null!;

    /// <summary>
    /// How long one publish may take. The outbox dispatcher holds the batch's row locks meanwhile, so a
    /// hanging sidecar must fail fast.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:01:00")]
    public TimeSpan PublishTimeout { get; init; }

    /// <summary>
    /// The token the sidecar sends in the dapr-api-token header on every call to the app: its
    /// APP_API_TOKEN. When set, the endpoints only the sidecar calls reject requests without it. Not set,
    /// e.g. in the tests or when the API runs without Dapr, nothing is checked.
    /// </summary>
    public string? AppApiToken { get; init; }
}
