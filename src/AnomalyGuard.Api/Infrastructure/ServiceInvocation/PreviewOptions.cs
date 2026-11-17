using System.ComponentModel.DataAnnotations;

namespace AnomalyGuard.Api.Infrastructure.ServiceInvocation;

/// <summary>Synchronous preview through Dapr Service Invocation; section "Preview" of the configuration.</summary>
public sealed class PreviewOptions
{
    public const string SectionName = "Preview";

    /// <summary>Dapr app id of the worker; the sidecar finds its address (mDNS in self-hosted mode).</summary>
    [Required]
    public string WorkerAppId { get; init; } = null!;

    /// <summary>
    /// How long the client waits. Dapr's own default is no help here: with the worker down, its sidecar
    /// retried for about 20-30 s before failing, so the application sets the limit.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.1", "00:00:30")]
    public TimeSpan Timeout { get; init; }
}
