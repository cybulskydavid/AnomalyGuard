using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Analyses;
using AnomalyGuard.Api.Application.Analyses.Contracts;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.Extensions.Options;

namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>
/// Registers a transaction: verifies account ownership, snapshots the preceding history into a context
/// and inserts one immutable row together with its pinned analysis request and the outbox message that
/// will carry the request to the worker. Every early return leaves the database transaction uncommitted,
/// which rolls it back and releases the account.
/// </summary>
/// <remarks>
/// Nothing is sent from here. The message is committed with the transaction and published by the outbox
/// dispatcher, so there is no second write that could fail after the commit (no dual write).
/// </remarks>
public sealed class CreateTransactionHandler(
    IAccountRepository accounts,
    ITransactionRepository transactions,
    IAnalysisRepository analyses,
    IOutbox outbox,
    IUnitOfWork unitOfWork,
    IOptions<AnalysisOptions> analysisOptions,
    TimeProvider timeProvider)
{
    public async Task<CreateTransactionResult> HandleAsync(
        Guid tenantId, CreateTransactionCommand command, CancellationToken cancellationToken)
    {
        // Left out of the body it arrives as the empty id, which no account has: an incomplete request, not an
        // unknown account.
        if (command.AccountId == Guid.Empty)
            return new CreateTransactionResult.Invalid($"{nameof(Transaction.AccountId)} is required.");

        // Registration reads the account's history and then writes a row that depends on it. The
        // transaction and the account lock make that one step per account: concurrent requests for the
        // same account run one after another, each seeing the transactions committed before it.
        await using var dbTransaction = await unitOfWork.BeginTransactionAsync(cancellationToken);

        var account = await accounts.LockForTenantAsync(command.AccountId, tenantId, cancellationToken);
        if (account is null)
        {
            // The status is not read again: it may have changed since the refusal.
            return await accounts.IsOwnedByTenantAsync(command.AccountId, tenantId, cancellationToken)
                ? new CreateTransactionResult.TenantSuspended()
                : new CreateTransactionResult.AccountNotFound();
        }

        if (account.Status != AccountStatus.Active)
            return new CreateTransactionResult.AccountNotActive();

        var occurredAt = Transaction.AtStoredPrecision(command.OccurredAt.ToUniversalTime());
        // Taken while holding the lock, so ReceivedAt follows the order in which transactions were registered.
        var receivedAt = timeProvider.GetUtcNow();

        Transaction transaction;
        try
        {
            // Checked here as well as in Transaction.Create: the history query already sends it to the database.
            var merchantId = Guard.RequiredText(command.MerchantId, nameof(Transaction.MerchantId));
            var history = await transactions.GetHistoryBeforeAsync(account.Id, occurredAt, merchantId, cancellationToken);

            transaction = Transaction.Create(
                account.Id,
                command.ExternalTransactionId,
                command.Amount,
                command.Currency,
                merchantId,
                command.MerchantCategory,
                occurredAt,
                receivedAt,
                TransactionContext.Calculate(occurredAt, command.Currency, history, receivedAt));
        }
        catch (DomainException ex)
        {
            return new CreateTransactionResult.Invalid(ex.Message);
        }

        // The profile and model are pinned now, so a redelivered request is analysed the same way even
        // if the account gets a newer profile in the meantime.
        var profile = await analyses.GetCurrentProfileAsync(account.Id, cancellationToken);
        var options = analysisOptions.Value;
        var request = AnalysisRequest.Create(
            transaction,
            profile,
            options.ModelVersion,
            AnalysisModel.FeatureSchemaVersion,
            options.ProfileFreshnessLimit,
            receivedAt);

        transactions.Add(transaction);
        analyses.AddRequest(request);
        outbox.Add(AnalysisRequestedV1.Topic, AnalysisRequestedV1.From(tenantId, account.CustomerId, transaction, profile, request));

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // The other keys of the new rows are freshly generated ids, so the only unique constraint
            // that client input can hit is (account_id, external_transaction_id).
            return new CreateTransactionResult.DuplicateExternalTransactionId();
        }

        await dbTransaction.CommitAsync(cancellationToken);

        return new CreateTransactionResult.Created(transaction.Id);
    }
}
