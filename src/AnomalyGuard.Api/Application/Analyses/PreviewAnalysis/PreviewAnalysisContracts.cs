namespace AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

/// <summary>
/// Features to score, supplied directly instead of being calculated from an account (synthetic input).
/// Also the JSON body of POST /analysis/preview and of the call to the worker's /analyze/preview.
/// </summary>
/// <remarks>
/// Every feature must be present in the JSON (read with the strict contract options): a missing count or
/// flag would otherwise become 0 or false, which is a different input, not "unknown".
/// </remarks>
/// <param name="Profile">
/// The account's usual behaviour; null or left out scores the transaction as a cold start. When given,
/// both of its statistics must be present.
/// </param>
public sealed record PreviewAnalysisRequest(
    decimal Amount,
    string? Currency,
    int TransactionsLast5Minutes,
    int TransactionsLast24Hours,
    bool IsNewMerchant,
    PreviewAnalysisRequest.ProfileData? Profile = null)
{
    public sealed record ProfileData(decimal MedianAmount, double AverageDailyTransactions);
}

/// <summary>
/// The worker's answer, passed on unchanged once the handler has checked it can be used. The score is a
/// rule count, not a probability.
/// </summary>
public sealed record PreviewAnalysisResponse(
    bool IsAnomaly,
    double Score,
    string ModelVersion,
    IReadOnlyList<string> Reasons);
