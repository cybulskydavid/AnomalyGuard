using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Domain rules of pinning an analysis request; pure, without HTTP or a database.</summary>
public sealed class AnalysisRequestTests
{
    private static readonly DateTimeOffset RequestedAt = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan FreshnessLimit = TimeSpan.FromDays(30);
    private static readonly Guid AccountId = Guid.NewGuid();

    private static Transaction TransactionOf(Guid accountId) => Transaction.Create(
        accountId, "ext-1", 100m, "PLN", "merchant-1", null, RequestedAt, RequestedAt,
        TransactionContext.Calculate(RequestedAt, "PLN", new AccountHistory([], null, false), RequestedAt));

    private static BehavioralProfile ProfileCalculatedAt(DateTimeOffset calculatedAt, Guid? accountId = null) =>
        BehavioralProfile.Create(
            Guid.NewGuid(), accountId ?? AccountId, 1, 120m, 150m, 3.2, calculatedAt.AddDays(-30), calculatedAt, calculatedAt);

    public static TheoryData<TimeSpan, bool> ProfileAges => new()
    {
        { FreshnessLimit, false },                          // exactly at the limit: still fresh
        { FreshnessLimit + TimeSpan.FromTicks(1), true }    // just past it: stale
    };

    [Theory]
    [MemberData(nameof(ProfileAges))]
    public void Profile_past_the_freshness_limit_is_still_pinned_but_marked_stale(TimeSpan age, bool stale)
    {
        var profile = ProfileCalculatedAt(RequestedAt - age);

        var request = AnalysisRequest.Create(TransactionOf(AccountId), profile, "rules-v0", 1, FreshnessLimit, RequestedAt);

        Assert.Equal(profile.Id, request.BehavioralProfileId);
        Assert.Equal(stale, request.ProfileWasStale);
    }

    [Fact]
    public void Cold_start_is_never_stale()
    {
        var request = AnalysisRequest.Create(TransactionOf(AccountId), null, "rules-v0", 1, FreshnessLimit, RequestedAt);

        Assert.Null(request.BehavioralProfileId);
        Assert.False(request.ProfileWasStale);
    }

    [Fact]
    public void Profile_of_another_account_is_rejected()
    {
        var foreignProfile = ProfileCalculatedAt(RequestedAt, accountId: Guid.NewGuid());

        Assert.Throws<DomainException>(() =>
            AnalysisRequest.Create(TransactionOf(AccountId), foreignProfile, "rules-v0", 1, FreshnessLimit, RequestedAt));
    }
}
