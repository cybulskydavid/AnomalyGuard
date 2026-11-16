using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Accounts;

/// <summary>
/// Versioned read model: statistics of an account's typical behaviour over a past window, used as a
/// baseline when a transaction is analysed. An account has many versions and at most one current one.
/// </summary>
/// <remarks>
/// The statistics are immutable; a newer picture of the account is a new version, never an update.
/// Only <see cref="IsCurrent"/> changes, when a newer version takes over. An account without any
/// profile is a cold start and is analysed without a baseline.
/// </remarks>
public sealed class BehavioralProfile
{
    public Guid Id { get; private set; }
    public Guid AccountId { get; private set; }

    /// <summary>Sequence number within the account, starting at 1; unique per account.</summary>
    public int Version { get; private set; }

    /// <summary>True for the version new analyses should use. At most one per account; there may be none.</summary>
    public bool IsCurrent { get; private set; }

    /// <summary>Median transaction amount in the window. Amounts are not converted between currencies.</summary>
    public decimal MedianAmount { get; private set; }

    /// <summary>Mean transaction amount in the window.</summary>
    public decimal AverageAmount { get; private set; }

    /// <summary>Mean number of transactions per day in the window.</summary>
    public double AverageDailyTransactions { get; private set; }

    /// <summary>Start of the history the statistics were calculated from (UTC, inclusive).</summary>
    public DateTimeOffset WindowFrom { get; private set; }

    /// <summary>End of the history the statistics were calculated from (UTC, exclusive).</summary>
    public DateTimeOffset WindowTo { get; private set; }

    /// <summary>When this version was calculated (UTC); the basis for judging whether it is stale.</summary>
    public DateTimeOffset CalculatedAt { get; private set; }

    private BehavioralProfile() { } // EF Core

    /// <summary>Creates a new current version. The caller must retire the previous current version first.</summary>
    /// <exception cref="DomainException">An id is empty, the version or a statistic is out of range, or the window is empty.</exception>
    public static BehavioralProfile Create(
        Guid id,
        Guid accountId,
        int version,
        decimal medianAmount,
        decimal averageAmount,
        double averageDailyTransactions,
        DateTimeOffset windowFrom,
        DateTimeOffset windowTo,
        DateTimeOffset calculatedAt)
    {
        if (version < 1)
            throw new DomainException($"{nameof(Version)} must be at least 1.");

        if (medianAmount < 0 || averageAmount < 0)
            throw new DomainException($"{nameof(MedianAmount)} and {nameof(AverageAmount)} cannot be negative.");

        if (!double.IsFinite(averageDailyTransactions) || averageDailyTransactions < 0)
            throw new DomainException($"{nameof(AverageDailyTransactions)} must be a non-negative number.");

        if (windowFrom >= windowTo)
            throw new DomainException($"{nameof(WindowFrom)} must be earlier than {nameof(WindowTo)}.");

        return new BehavioralProfile
        {
            Id = Guard.NotEmpty(id, $"{nameof(BehavioralProfile)}{nameof(Id)}"),
            AccountId = Guard.NotEmpty(accountId, nameof(AccountId)),
            Version = version,
            IsCurrent = true,
            MedianAmount = medianAmount,
            AverageAmount = averageAmount,
            AverageDailyTransactions = averageDailyTransactions,
            WindowFrom = windowFrom.ToUniversalTime(),
            WindowTo = windowTo.ToUniversalTime(),
            CalculatedAt = Guard.NotDefault(calculatedAt, nameof(CalculatedAt)).ToUniversalTime()
        };
    }

    /// <summary>
    /// Marks this version as superseded. Analyses that already used it keep pointing at it;
    /// retiring twice is a no-op.
    /// </summary>
    public void Retire() => IsCurrent = false;
}
