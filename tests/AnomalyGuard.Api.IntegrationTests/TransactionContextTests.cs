using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The snapshot of an account's history: its windows and sums, pure, without HTTP or a database.</summary>
public sealed class TransactionContextTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);

    private static PrecedingTransaction Earlier(TimeSpan ago, decimal amount = 10m, string currency = "PLN") =>
        new(At - ago, amount, currency);

    /// <summary>A history whose last transaction is the latest of <paramref name="recent"/> before <see cref="At"/>.</summary>
    private static TransactionContext Calculate(params PrecedingTransaction[] recent)
    {
        var preceding = recent.Where(t => t.OccurredAt < At).ToList();
        var last = preceding.Count == 0 ? (DateTimeOffset?)null : preceding.Max(t => t.OccurredAt);
        return TransactionContext.Calculate(At, "PLN", new AccountHistory(recent, last, preceding.Count > 0), At);
    }

    [Fact]
    public void Each_window_includes_its_start()
    {
        var context = Calculate(
            Earlier(TimeSpan.FromMinutes(5)),
            Earlier(TimeSpan.FromHours(1)),
            Earlier(TimeSpan.FromHours(24)),
            Earlier(TimeSpan.FromHours(24) + TimeSpan.FromTicks(1))); // just before the longest window

        Assert.Equal(1, context.TransactionsLast5Minutes);
        Assert.Equal(2, context.TransactionsLastHour);
        Assert.Equal(3, context.TransactionsLast24Hours);
    }

    [Fact]
    public void Transaction_at_the_same_moment_is_not_part_of_the_history()
    {
        var context = Calculate(Earlier(TimeSpan.Zero), Earlier(TimeSpan.FromMinutes(1)));

        Assert.Equal(1, context.TransactionsLast5Minutes);
        Assert.Equal(1.0, context.MinutesSinceLastTransaction);
    }

    [Fact]
    public void Spending_today_counts_the_same_currency_since_midnight_utc()
    {
        var context = Calculate(
            Earlier(TimeSpan.FromHours(1), 10.10m),
            Earlier(TimeSpan.FromHours(2), 0.20m),
            Earlier(TimeSpan.FromHours(1), 99m, "EUR"),    // another currency: never summed
            Earlier(TimeSpan.FromHours(13), 50m));         // 23:00 the day before

        Assert.Equal(10.30m, context.AmountSpentTodaySameCurrency);
    }

    [Fact]
    public void First_transaction_of_an_account_has_no_previous_one_and_a_new_merchant()
    {
        var context = Calculate();

        Assert.Null(context.MinutesSinceLastTransaction);
        Assert.True(context.IsNewMerchant);
        Assert.Equal(0, context.TransactionsLast24Hours);
    }

    [Fact]
    public void History_that_contradicts_itself_is_rejected()
    {
        var future = new AccountHistory([], At, MerchantSeen: true);                 // a last transaction not before this one
        var noLast = new AccountHistory([Earlier(TimeSpan.FromMinutes(1))], null, true); // history without a last transaction

        Assert.Throws<DomainException>(() => TransactionContext.Calculate(At, "PLN", future, At));
        Assert.Throws<DomainException>(() => TransactionContext.Calculate(At, "PLN", noLast, At));
    }
}
