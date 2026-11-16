using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Write side of transactions plus the history queries needed to calculate a context.</summary>
public interface ITransactionRepository
{
    /// <summary>Tracks a new transaction; it is inserted when the unit of work is saved.</summary>
    void Add(Transaction transaction);

    /// <summary>Transactions of the account with OccurredAt in [from, before).</summary>
    Task<IReadOnlyList<PrecedingTransaction>> GetPrecedingAsync(
        Guid accountId, DateTimeOffset from, DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>OccurredAt of the latest transaction of the account strictly before <paramref name="before"/>.</summary>
    Task<DateTimeOffset?> GetLastOccurredAtAsync(
        Guid accountId, DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>True if the account already paid this merchant strictly before <paramref name="before"/>.</summary>
    Task<bool> HasMerchantBeforeAsync(
        Guid accountId, string merchantId, DateTimeOffset before, CancellationToken cancellationToken);
}
