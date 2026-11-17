using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Analysis requests, their results and the profiles they are pinned to.</summary>
public interface IAnalysisRepository
{
    /// <summary>The account's current profile version, or null for a cold start.</summary>
    Task<BehavioralProfile?> GetCurrentProfileAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Tracks a new request; it is inserted when the unit of work is saved.</summary>
    void AddRequest(AnalysisRequest request);

    Task<AnalysisRequest?> FindRequestAsync(Guid analysisId, CancellationToken cancellationToken);

    Task<bool> HasAnalysisAsync(Guid transactionId, CancellationToken cancellationToken);

    /// <summary>Tracks a new analysis; it is inserted when the unit of work is saved.</summary>
    void AddAnalysis(Analysis analysis);
}
