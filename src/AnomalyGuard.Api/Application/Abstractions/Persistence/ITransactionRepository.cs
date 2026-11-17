using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Write side of transactions plus the history query needed to calculate a context.</summary>
public interface ITransactionRepository
{
    /// <summary>Tracks a new transaction; it is inserted when the unit of work is saved.</summary>
    void Add(Transaction transaction);

    /// <summary>
    /// History of the account strictly before <paramref name="before"/>, with <paramref name="merchantId"/>
    /// looked up across all of it.
    /// </summary>
    Task<AccountHistory> GetHistoryBeforeAsync(
        Guid accountId, DateTimeOffset before, string? merchantId, CancellationToken cancellationToken);
}
