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
    /// How long a publish may take. Publishing runs while the client waits for its 201, so a missing
    /// sidecar must fail fast.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:01:00")]
    public TimeSpan PublishTimeout { get; init; }
}
