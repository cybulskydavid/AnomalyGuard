using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Analyses.CompleteAnalysis;

/// <summary>
/// Stores the result of an analysis request. The broker delivers at least once, so the same result
/// may arrive several times, also concurrently; it is stored once and every copy is acknowledged.
/// </summary>
/// <remarks>
/// The message is checked against the stored request, not trusted: its analysis id must be known and its
/// transaction, profile and model must be the ones that were pinned. The tenant id it carries is ignored.
/// </remarks>
public sealed class CompleteAnalysisHandler(IAnalysisRepository analyses, IUnitOfWork unitOfWork)
{
    public async Task<CompleteAnalysisResult> HandleAsync(TransactionAnalyzedV1 message, CancellationToken cancellationToken)
    {
        if (message.SchemaVersion != 1)
            return Rejected($"Unsupported schemaVersion {message.SchemaVersion}.");

        var request = await analyses.FindRequestAsync(message.AnalysisId, cancellationToken);
        if (request is null)
            return Rejected($"No analysis request has id {message.AnalysisId}.");

        if (message.TransactionId != request.TransactionId)
            return Rejected("transactionId does not match the analysis request.");

        if (message.BehavioralProfileId != request.BehavioralProfileId)
            return Rejected("behavioralProfileId does not match the profile pinned in the analysis request.");

        var result = message.Result;
        if (result.ModelVersion != request.ModelVersion || result.FeatureSchemaVersion != request.FeatureSchemaVersion)
            return Rejected("The model or feature schema does not match the analysis request.");

        // Fast path for a redelivery; the primary key below still decides when two copies race.
        if (await analyses.HasAnalysisAsync(request.TransactionId, cancellationToken))
            return new CompleteAnalysisResult.AlreadyCompleted();

        Analysis analysis;
        try
        {
            analysis = Analysis.Create(request, result.IsAnomaly, result.AnomalyScore, result.AnalyzedAt);
        }
        catch (DomainException ex)
        {
            return Rejected(ex.Message);
        }

        analyses.AddAnalysis(analysis);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // A transaction has exactly one request, so the analysis stored in the meantime came from
            // this same request: a concurrent copy of this message.
            return new CompleteAnalysisResult.AlreadyCompleted();
        }

        return new CompleteAnalysisResult.Completed();
    }

    private static CompleteAnalysisResult.Rejected Rejected(string reason) => new(reason);
}
