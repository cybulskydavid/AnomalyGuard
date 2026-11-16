using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>Registers a transaction: verifies account ownership, snapshots the preceding history into a context and inserts one immutable row.</summary>
public sealed class CreateTransactionHandler(
    IAccountRepository accounts,
    ITransactionRepository transactions,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<CreateTransactionResult> HandleAsync(
        CreateTransactionCommand command, CancellationToken cancellationToken)
    {
        var account = await accounts.GetForTenantAsync(command.AccountId, command.TenantId, cancellationToken);
        if (account is null)
            return new CreateTransactionResult.AccountNotFound();

        if (account.Status != AccountStatus.Active)
            return new CreateTransactionResult.AccountNotActive();

        var occurredAt = command.OccurredAt.ToUniversalTime();
        var receivedAt = timeProvider.GetUtcNow();

        // Known limitation: the history is read without locking the account, so two concurrent requests
        // for the same account can both calculate their context without seeing each other.
        var history = await transactions.GetPrecedingAsync(
            account.Id, TransactionContext.HistoryStart(occurredAt), occurredAt, cancellationToken);
        var lastOccurredAt = await transactions.GetLastOccurredAtAsync(account.Id, occurredAt, cancellationToken);
        var merchantSeen = !string.IsNullOrWhiteSpace(command.MerchantId)
            && await transactions.HasMerchantBeforeAsync(account.Id, command.MerchantId, occurredAt, cancellationToken);

        Transaction transaction;
        try
        {
            var context = TransactionContext.Calculate(
                occurredAt, command.Currency, history, lastOccurredAt, !merchantSeen, receivedAt);

            transaction = Transaction.Create(
                account.Id,
                command.ExternalTransactionId,
                command.Amount,
                command.Currency,
                command.MerchantId,
                command.MerchantCategory,
                occurredAt,
                receivedAt,
                context);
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

        return new CreateTransactionResult.Created(transaction.Id);
    }
}
