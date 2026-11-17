using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

public sealed class AnalysisRepository(AnomalyGuardDbContext dbContext) : IAnalysisRepository
{
    public Task<BehavioralProfile?> GetCurrentProfileAsync(Guid accountId, CancellationToken cancellationToken) =>
        dbContext.BehavioralProfiles.AsNoTracking()
            .SingleOrDefaultAsync(p => p.AccountId == accountId && p.IsCurrent, cancellationToken);

    public void AddRequest(AnalysisRequest request) => dbContext.AnalysisRequests.Add(request);

    public Task<AnalysisRequest?> FindRequestAsync(Guid analysisId, CancellationToken cancellationToken) =>
        dbContext.AnalysisRequests.AsNoTracking()
            .SingleOrDefaultAsync(r => r.AnalysisId == analysisId, cancellationToken);

    public Task<bool> HasAnalysisAsync(Guid transactionId, CancellationToken cancellationToken) =>
        dbContext.Analyses.AnyAsync(a => a.TransactionId == transactionId, cancellationToken);

    public void AddAnalysis(Analysis analysis) => dbContext.Analyses.Add(analysis);
}
