using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>
/// Immutable result of analysing one transaction. It is not an aggregate root: it exists only for its
/// transaction, is inserted once after a successful analysis and never updated.
/// </summary>
/// <remarks>
/// A transaction has at most one analysis. A missing analysis means "not completed" - it may be queued,
/// failed or never requested - not a guaranteed pending state.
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

    /// <summary>Creates the result for <paramref name="transaction"/>.</summary>
    /// <param name="transaction">The analysed transaction.</param>
    /// <param name="profile">The profile version used, or null for a cold start. Must belong to the transaction's account.</param>
    /// <exception cref="DomainException">
    /// The profile belongs to another account, a stale profile is reported without a profile,
    /// or a value is missing or out of range.
    /// </exception>
    public static Analysis Create(
        Transaction transaction,
        BehavioralProfile? profile,
        Guid analysisId,
        bool isAnomaly,
        double anomalyScore,
        string modelVersion,
        int featureSchemaVersion,
        bool profileWasStale,
        DateTimeOffset analyzedAt)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        // A foreign key cannot express this rule, so it is enforced here.
        if (profile is not null && profile.AccountId != transaction.AccountId)
            throw new DomainException("Behavioral profile belongs to a different account than the transaction.");

        if (profile is null && profileWasStale)
            throw new DomainException("An analysis without a profile cannot report a stale profile.");

        if (!double.IsFinite(anomalyScore))
            throw new DomainException($"{nameof(AnomalyScore)} must be a finite number.");

        if (featureSchemaVersion < 1)
            throw new DomainException($"{nameof(FeatureSchemaVersion)} must be at least 1.");

        return new Analysis
        {
            TransactionId = transaction.Id,
            AnalysisId = Guard.NotEmpty(analysisId, nameof(AnalysisId)),
            BehavioralProfileId = profile?.Id,
            IsAnomaly = isAnomaly,
            AnomalyScore = anomalyScore,
            ModelVersion = Guard.RequiredText(modelVersion, nameof(ModelVersion), MaxModelVersionLength),
            FeatureSchemaVersion = featureSchemaVersion,
            ProfileWasStale = profileWasStale,
            AnalyzedAt = Guard.NotDefault(analyzedAt, nameof(AnalyzedAt)).ToUniversalTime()
        };
    }
}
