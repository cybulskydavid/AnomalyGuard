using System.Globalization;
using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

/// <summary>
/// Scores features without registering anything: no Transaction, no Analysis, no message. The worker is
/// called synchronously, so unlike the Pub/Sub path a worker that is down is an error for the caller
/// right away, not a request that waits in the broker. The worker's answer is checked before it is passed on.
/// </summary>
public sealed class PreviewAnalysisHandler(IAnalysisPreviewClient client)
{
    public async Task<PreviewAnalysisResult> HandleAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken)
    {
        if (Validate(request) is { } reason)
            return new PreviewAnalysisResult.Invalid(reason);

        PreviewAnalysisResponse response;
        try
        {
            response = await client.PreviewAsync(request, cancellationToken);
        }
        catch (AnalysisWorkerUnavailableException ex) when (ex.TimedOut)
        {
            return new PreviewAnalysisResult.WorkerTimedOut();
        }
        catch (AnalysisWorkerUnavailableException ex)
        {
            return new PreviewAnalysisResult.WorkerUnavailable(ex.Message);
        }

        // The adapter only checks the shape of the JSON. An answer it reads without error can still be
        // unusable, e.g. "score": 1e999 reads as +Infinity, which cannot even be written back as JSON.
        return CheckAnswer(response) is { } problem
            ? new PreviewAnalysisResult.WorkerUnavailable($"The worker's answer cannot be used: {problem}")
            : new PreviewAnalysisResult.Scored(response);
    }

    /// <summary>The same score rule a stored <see cref="Analysis"/> has; null when the answer can be used.</summary>
    private static string? CheckAnswer(PreviewAnalysisResponse response)
    {
        if (!double.IsFinite(response.Score))
            return "score is not a finite number.";

        if (string.IsNullOrWhiteSpace(response.ModelVersion))
            return "modelVersion is empty.";

        if (response.Reasons is null || response.Reasons.Any(string.IsNullOrWhiteSpace))
            return "reasons are missing or contain an empty entry.";

        return null;
    }

    /// <summary>The same limits a registered transaction and its context have; null when the request is valid.</summary>
    private static string? Validate(PreviewAnalysisRequest request)
    {
        if (request.Amount <= 0 || request.Amount > Transaction.MaxAmount
            || decimal.Round(request.Amount, Transaction.AmountDecimalPlaces) != request.Amount)
            return $"amount must be positive, at most {Transaction.MaxAmount.ToString(CultureInfo.InvariantCulture)}, " +
                   $"with at most {Transaction.AmountDecimalPlaces} decimal places.";

        if (request.Currency is not { Length: 3 } currency || !currency.All(c => c is >= 'A' and <= 'Z'))
            return "currency must be a three-letter upper-case ISO 4217 code.";

        if (request.TransactionsLast5Minutes < 0 || request.TransactionsLast24Hours < request.TransactionsLast5Minutes)
            return "transaction counts cannot be negative, and the 5-minute count cannot exceed the 24-hour count.";

        if (request.Profile is { } profile
            && (profile.MedianAmount < 0 || profile.MedianAmount > Transaction.MaxAmount
                || decimal.Round(profile.MedianAmount, Transaction.AmountDecimalPlaces) != profile.MedianAmount
                || !double.IsFinite(profile.AverageDailyTransactions) || profile.AverageDailyTransactions < 0))
            return "profile statistics cannot be negative, and the median follows the rules of an amount.";

        return null;
    }
}
