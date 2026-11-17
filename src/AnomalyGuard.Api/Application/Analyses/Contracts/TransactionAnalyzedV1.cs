namespace AnomalyGuard.Api.Application.Analyses.Contracts;

/// <summary>
/// Message on topic <c>transaction.analyzed.v1</c> (worker -> .NET): the result of one analysis request.
/// </summary>
/// <remarks>
/// Nothing in it is trusted on its own: <see cref="AnalysisId"/> must match a stored request and the
/// other ids and versions must agree with it. <see cref="TenantId"/> is informational only.
/// Read with <see cref="ContractJson.Options"/>, so every property must be present and only
/// <see cref="BehavioralProfileId"/> may be null (cold start).
/// </remarks>
public sealed record TransactionAnalyzedV1(
    Guid EventId,
    int SchemaVersion,
    Guid AnalysisId,
    Guid TenantId,
    Guid TransactionId,
    Guid? BehavioralProfileId,
    TransactionAnalyzedV1.ResultData Result)
{
    public const string Topic = "transaction.analyzed.v1";

    public sealed record ResultData(
        bool IsAnomaly,
        double AnomalyScore,
        string ModelVersion,
        int FeatureSchemaVersion,
        DateTimeOffset AnalyzedAt);
}
