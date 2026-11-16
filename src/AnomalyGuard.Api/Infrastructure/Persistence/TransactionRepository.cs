using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>EF Core implementation of the transaction write side and of the history queries used to build a context.</summary>
public sealed class TransactionRepository(AnomalyGuardDbContext dbContext) : ITransactionRepository
{
    public void Add(Transaction transaction) => dbContext.Transactions.Add(transaction);

    public async Task<IReadOnlyList<PrecedingTransaction>> GetPrecedingAsync(
        Guid accountId, DateTimeOffset from, DateTimeOffset before, CancellationToken cancellationToken)
    {
        return await dbContext.Transactions
            .AsNoTracking()
            .Where(t => t.AccountId == accountId && t.OccurredAt >= from && t.OccurredAt < before)
            .Select(t => new PrecedingTransaction(t.OccurredAt, t.Amount, t.Currency))
            .ToListAsync(cancellationToken);
    }

    public Task<DateTimeOffset?> GetLastOccurredAtAsync(
        Guid accountId, DateTimeOffset before, CancellationToken cancellationToken)
    {
        return dbContext.Transactions
            .Where(t => t.AccountId == accountId && t.OccurredAt < before)
            .MaxAsync(t => (DateTimeOffset?)t.OccurredAt, cancellationToken);
    }

    public Task<bool> HasMerchantBeforeAsync(
        Guid accountId, string merchantId, DateTimeOffset before, CancellationToken cancellationToken)
    {
        return dbContext.Transactions.AnyAsync(
            t => t.AccountId == accountId && t.MerchantId == merchantId && t.OccurredAt < before,
            cancellationToken);
    }
}
