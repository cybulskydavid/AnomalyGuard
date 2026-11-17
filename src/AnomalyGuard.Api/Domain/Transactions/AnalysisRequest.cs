using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Transactions;

/// <summary>
/// The pinned input of one transaction's analysis, stored together with the transaction. It fixes the
/// analysis id, the profile version and the model before the request leaves the service, so a
/// redelivered or retried request is analysed the same way and a returning result can be checked
/// against what was asked for.
/// </summary>
/// <remarks>
/// Immutable, one per transaction. It records the intent only: whether the request was delivered is
/// not tracked, so a failed publish leaves a request without a result (see the README).
/// </remarks>
public sealed class AnalysisRequest
{
    /// <summary>The transaction to analyse; also the identity of the request (one per transaction).</summary>
    public Guid TransactionId { get; private set; }

    /// <summary>Id of the logical analysis; repeated on every redelivery and carried back by the result.</summary>
    public Guid AnalysisId { get; private set; }

    /// <summary>Profile version pinned as the baseline; null for a cold start.</summary>
    public Guid? BehavioralProfileId { get; private set; }

    /// <summary>Model the result must come from, e.g. "rules-v0".</summary>
    public string ModelVersion { get; private set; } = null!;

    /// <summary>Version of the feature set the model is given.</summary>
    public int FeatureSchemaVersion { get; private set; }

    /// <summary>
    /// True when the pinned profile was older than the freshness limit; the profile is used anyway
    /// (soft freshness).
    /// </summary>
    public bool ProfileWasStale { get; private set; }

    /// <summary>When the request was created (UTC).</summary>
    public DateTimeOffset RequestedAt { get; private set; }

    private AnalysisRequest() { } // EF Core

    /// <summary>Pins the analysis of <paramref name="transaction"/> to <paramref name="profile"/> and a model.</summary>
    /// <param name="profile">The account's current profile, or null for a cold start.</param>
    /// <param name="profileFreshnessLimit">Age above which the profile counts as stale.</param>
    /// <exception cref="DomainException">The profile belongs to another account, or a value is missing or out of range.</exception>
    public static AnalysisRequest Create(
        Transaction transaction,
        BehavioralProfile? profile,
        string modelVersion,
        int featureSchemaVersion,
        TimeSpan profileFreshnessLimit,
        DateTimeOffset requestedAt)
    {
        ArgumentNullException.ThrowIfNull(transaction);

        if (profile is not null && profile.AccountId != transaction.AccountId)
            throw new DomainException("Behavioral profile belongs to a different account than the transaction.");

        if (featureSchemaVersion < 1)
            throw new DomainException($"{nameof(FeatureSchemaVersion)} must be at least 1.");

        Guard.NotDefault(requestedAt, nameof(RequestedAt));

        return new AnalysisRequest
        {
            TransactionId = transaction.Id,
            AnalysisId = Guid.CreateVersion7(requestedAt),
            BehavioralProfileId = profile?.Id,
            ModelVersion = Guard.RequiredText(modelVersion, nameof(ModelVersion), Analysis.MaxModelVersionLength),
            FeatureSchemaVersion = featureSchemaVersion,
            ProfileWasStale = profile is not null && requestedAt - profile.CalculatedAt > profileFreshnessLimit,
            RequestedAt = requestedAt.ToUniversalTime()
        };
    }
}
