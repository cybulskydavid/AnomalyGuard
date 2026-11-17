using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>
/// Registers a transaction: verifies account ownership, snapshots the preceding history into a context
/// and inserts one immutable row. Every early return leaves the database transaction uncommitted,
/// which rolls it back and releases the account.
/// </summary>
public sealed class CreateTransactionHandler(
    IAccountRepository accounts,
    ITransactionRepository transactions,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<CreateTransactionResult> HandleAsync(
        Guid tenantId, CreateTransactionCommand command, CancellationToken cancellationToken)
    {
        // Registration reads the account's history and then writes a row that depends on it. The
        // transaction and the account lock make that one step per account: concurrent requests for the
        // same account run one after another, each seeing the transactions committed before it.
        await using var dbTransaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var account = await accounts.LockForTenantAsync(command.AccountId, tenantId, cancellationToken);
        if (account is null)
            return new CreateTransactionResult.AccountNotFound();

        if (account.Status != AccountStatus.Active)
            return new CreateTransactionResult.AccountNotActive();

        var occurredAt = command.OccurredAt.ToUniversalTime();
        // Taken while holding the lock, so ReceivedAt follows the order in which transactions were registered.
        var receivedAt = timeProvider.GetUtcNow();

        var history = await transactions.GetHistoryBeforeAsync(
            account.Id, occurredAt, command.MerchantId, cancellationToken);

        Transaction transaction;
        try
        {
            transaction = Transaction.Create(
                account.Id,
                command.ExternalTransactionId,
                command.Amount,
                command.Currency,
                command.MerchantId,
                command.MerchantCategory,
                occurredAt,
                receivedAt,
                TransactionContext.Calculate(occurredAt, command.Currency, history, receivedAt));
        }
        catch (DomainException ex)
        {
            return new CreateTransactionResult.Invalid(ex.Message);
        }

        transactions.Add(transaction);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // The only unique constraint a new transaction can hit is (account_id, external_transaction_id).
            return new CreateTransactionResult.DuplicateExternalTransactionId();
        }

        await dbTransaction.CommitAsync(cancellationToken);

        return new CreateTransactionResult.Created(transaction.Id);
    }
}
