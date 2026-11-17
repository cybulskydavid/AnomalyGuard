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
/// Registers a transaction: verifies account ownership, snapshots the preceding history into a context,
/// inserts one immutable row together with its pinned analysis request, and then publishes the request.
/// Every early return leaves the database transaction uncommitted, which rolls it back and releases
/// the account.
/// </summary>
/// <remarks>
/// Saving and publishing are two separate writes (dual write): Dapr does not make them atomic. If the
/// publish fails after the commit, the transaction stays registered and its analysis never runs; the
/// failure is only logged. A transactional outbox would close this gap and is deliberately not built yet.
/// </remarks>
public sealed class CreateTransactionHandler(
    IAccountRepository accounts,
    ITransactionRepository transactions,
    IAnalysisRepository analyses,
    IUnitOfWork unitOfWork,
    IAnalysisRequestPublisher publisher,
    IOptions<AnalysisOptions> analysisOptions,
    TimeProvider timeProvider,
    ILogger<CreateTransactionHandler> logger)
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

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintViolationException)
        {
            // The other keys of the two rows are freshly generated ids, so the only unique constraint
            // that client input can hit is (account_id, external_transaction_id).
            return new CreateTransactionResult.DuplicateExternalTransactionId();
        }

        await dbTransaction.CommitAsync(cancellationToken);

        // Published only after the commit, so the worker never sees a transaction that was rolled back.
        await PublishAsync(AnalysisRequestedV1.From(tenantId, account.CustomerId, transaction, profile, request));

        return new CreateTransactionResult.Created(transaction.Id);
    }

    private async Task PublishAsync(AnalysisRequestedV1 message)
    {
        try
        {
            // Not cancelled with the HTTP request: the transaction is already committed, so a client
            // that disconnects now must not also cancel the analysis.
            await publisher.PublishAsync(message, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Deliberately any exception: the transaction is committed, so nothing that happens now may
            // turn the client's 201 into an error and invite a retry that would only get a 409.
            logger.LogError(ex,
                "Transaction {TransactionId} was registered, but analysis request {AnalysisId} was not published; " +
                "the transaction will stay without an analysis.",
                message.TransactionId, message.AnalysisId);
        }
    }
}
