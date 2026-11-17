using System.ComponentModel.DataAnnotations;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Analyses;

/// <summary>How new analysis requests are pinned; section "Analysis" of the configuration.</summary>
public sealed class AnalysisOptions
{
    public const string SectionName = "Analysis";

    /// <summary>Model the worker is asked to use, e.g. "rules-v0". The worker drops requests for a model it does not serve.</summary>
    [Required]
    [MaxLength(Analysis.MaxModelVersionLength)]
    public string ModelVersion { get; init; } = null!;

    /// <summary>A profile calculated longer ago than this is still used, but the analysis is marked stale.</summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "3650.00:00:00")]
    public TimeSpan ProfileFreshnessLimit { get; init; }
}
