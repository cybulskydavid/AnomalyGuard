using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>
/// Holds every caller until <paramref name="participants"/> have arrived, so concurrent requests are
/// guaranteed to be at the same point at the same time. Fails instead of hanging if they never all arrive.
/// </summary>
public sealed class TestBarrier(int participants)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrived;

    public int Arrived => Volatile.Read(ref _arrived);

    public async Task SignalAndWaitAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _arrived) == participants)
            _allArrived.TrySetResult();

        await _allArrived.Task.WaitAsync(Timeout, cancellationToken);
    }
}

/// <summary>Stops each registration right before it locks the account, until all have got there.</summary>
public sealed class AccountRepositoryWithBarrier(IAccountRepository inner, TestBarrier barrier) : IAccountRepository
{
    public async Task<Account?> LockForTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken)
    {
        await barrier.SignalAndWaitAsync(cancellationToken);
        return await inner.LockForTenantAsync(accountId, tenantId, cancellationToken);
    }

    public Task<bool> IsOwnedByTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken) =>
        inner.IsOwnedByTenantAsync(accountId, tenantId, cancellationToken);
}

/// <summary>Runs <paramref name="afterRefusal"/> right after an account was refused, before the reason is looked up.</summary>
public sealed class AccountRepositoryWithChangeAfterRefusal(IAccountRepository inner, Func<Task> afterRefusal) : IAccountRepository
{
    public async Task<Account?> LockForTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken)
    {
        var account = await inner.LockForTenantAsync(accountId, tenantId, cancellationToken);
        if (account is null)
            await afterRefusal();
        return account;
    }

    public Task<bool> IsOwnedByTenantAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken) =>
        inner.IsOwnedByTenantAsync(accountId, tenantId, cancellationToken);
}

/// <summary>
/// Stops each delivery right after it found no analysis yet, until all have got there: every copy then
/// goes on to insert, so the primary key has to decide.
/// </summary>
public sealed class AnalysisRepositoryWithBarrier(IAnalysisRepository inner, TestBarrier barrier) : IAnalysisRepository
{
    public async Task<bool> HasAnalysisAsync(Guid transactionId, CancellationToken cancellationToken)
    {
        var exists = await inner.HasAnalysisAsync(transactionId, cancellationToken);
        if (!exists)
            await barrier.SignalAndWaitAsync(cancellationToken);
        return exists;
    }

    public Task<BehavioralProfile?> GetCurrentProfileAsync(Guid accountId, CancellationToken cancellationToken) =>
        inner.GetCurrentProfileAsync(accountId, cancellationToken);

    public void AddRequest(AnalysisRequest request) => inner.AddRequest(request);

    public Task<AnalysisRequest?> FindRequestAsync(Guid analysisId, CancellationToken cancellationToken) =>
        inner.FindRequestAsync(analysisId, cancellationToken);

    public void AddAnalysis(Analysis analysis) => inner.AddAnalysis(analysis);
}
