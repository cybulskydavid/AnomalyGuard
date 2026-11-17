using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>
/// Immutable result of analysing one transaction. It is not an aggregate root: it exists only for its
/// transaction, is inserted once after a successful analysis and never updated.
/// </summary>
/// <remarks>
/// It can only be created from the transaction's <see cref="AnalysisRequest"/> and copies the pinned
/// analysis id, profile and model from it. A transaction has at most one analysis. A missing analysis
/// means "not completed" - it may be queued, failed or never delivered - not a guaranteed pending state.
/// </remarks>
public sealed class Analysis
{
    public const int MaxModelVersionLength = 100;

    /// <summary>The analysed transaction; also the identity of the analysis (one per transaction).</summary>
    public Guid TransactionId { get; private set; }

    /// <summary>
    /// Id of the analysis request, assigned when it was requested and repeated on every redelivery.
    /// The same id arriving again is a duplicate; a different id for the same transaction is a conflict.
    /// </summary>
    public Guid AnalysisId { get; private set; }

    /// <summary>Profile version used as the baseline; null for a cold start (the account had no profile).</summary>
    public Guid? BehavioralProfileId { get; private set; }

    public bool IsAnomaly { get; private set; }

    /// <summary>Raw score of the model. Not a probability of fraud; comparable only within one model version.</summary>
    public double AnomalyScore { get; private set; }

    /// <summary>Model that produced the result, e.g. "rules-v0".</summary>
    public string ModelVersion { get; private set; } = null!;

    /// <summary>Version of the feature set the model was given.</summary>
    public int FeatureSchemaVersion { get; private set; }

    /// <summary>True when the profile used was older than the freshness limit; the analysis ran anyway.</summary>
    public bool ProfileWasStale { get; private set; }

    /// <summary>When the model produced the result (UTC).</summary>
    public DateTimeOffset AnalyzedAt { get; private set; }

    private Analysis() { } // EF Core

    /// <summary>Creates the result of <paramref name="request"/>; the pinned values are copied from it.</summary>
    /// <exception cref="DomainException">The score is not a finite number or the analysis time is missing.</exception>
    public static Analysis Create(
        AnalysisRequest request, bool isAnomaly, double anomalyScore, DateTimeOffset analyzedAt)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!double.IsFinite(anomalyScore))
            throw new DomainException($"{nameof(AnomalyScore)} must be a finite number.");

        // The request already checked that the profile belongs to the transaction's account.
        return new Analysis
        {
            TransactionId = request.TransactionId,
            AnalysisId = request.AnalysisId,
            BehavioralProfileId = request.BehavioralProfileId,
            IsAnomaly = isAnomaly,
            AnomalyScore = anomalyScore,
            ModelVersion = request.ModelVersion,
            FeatureSchemaVersion = request.FeatureSchemaVersion,
            ProfileWasStale = request.ProfileWasStale,
            AnalyzedAt = Guard.NotDefault(analyzedAt, nameof(AnalyzedAt)).ToUniversalTime()
        };
    }
}
