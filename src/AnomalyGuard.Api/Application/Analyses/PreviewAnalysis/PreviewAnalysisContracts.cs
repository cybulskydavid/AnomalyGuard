namespace AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

/// <summary>
/// Features to score, supplied directly instead of being calculated from an account (synthetic input).
/// Also the JSON body of POST /analysis/preview and of the call to the worker's /analyze/preview.
/// </summary>
/// <param name="Profile">The account's usual behaviour; null scores the transaction as a cold start.</param>
public sealed record PreviewAnalysisRequest(
    decimal Amount,
    string? Currency,
    int TransactionsLast5Minutes,
    int TransactionsLast24Hours,
    bool IsNewMerchant,
    PreviewAnalysisRequest.ProfileData? Profile)
{
    public sealed record ProfileData(decimal MedianAmount, double AverageDailyTransactions);
}

/// <summary>The worker's answer, passed on unchanged. The score is a rule count, not a probability.</summary>
public sealed record PreviewAnalysisResponse(
    bool IsAnomaly,
    double Score,
    string ModelVersion,
    IReadOnlyList<string> Reasons);
