namespace AnomalyGuard.Api.Application.Analyses;

/// <summary>Fixed by the code rather than configured: what the API sends is what this code builds.</summary>
public static class AnalysisModel
{
    /// <summary>Version of the feature set in <see cref="Contracts.AnalysisRequestedV1"/>; changes only with the code.</summary>
    public const int FeatureSchemaVersion = 1;
}
