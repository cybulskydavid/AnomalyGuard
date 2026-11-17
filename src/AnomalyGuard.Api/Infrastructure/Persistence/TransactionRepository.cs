using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>EF Core implementation of the transaction write side and of the history query used to build a context.</summary>
public sealed class TransactionRepository(AnomalyGuardDbContext dbContext) : ITransactionRepository
{
    public void Add(Transaction transaction) => dbContext.Transactions.Add(transaction);

    public async Task<AccountHistory> GetHistoryBeforeAsync(
        Guid accountId, DateTimeOffset before, string? merchantId, CancellationToken cancellationToken)
    {
        var earlier = dbContext.Transactions
            .AsNoTracking()
            .Where(t => t.AccountId == accountId && t.OccurredAt < before);
        var windowStart = TransactionContext.HistoryStart(before);

        var recent = await earlier
            .Where(t => t.OccurredAt >= windowStart)
            .Select(t => new PrecedingTransaction(t.OccurredAt, t.Amount, t.Currency))
            .ToListAsync(cancellationToken);
        var lastTransactionAt = await earlier.MaxAsync(t => (DateTimeOffset?)t.OccurredAt, cancellationToken);
        var merchantSeen = await earlier.AnyAsync(t => t.MerchantId == merchantId, cancellationToken);

        return new AccountHistory(recent, lastTransactionAt, merchantSeen);
    }
}
