namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Commits everything the repositories tracked during the current request as one database transaction.</summary>
public interface IUnitOfWork
{
    /// <exception cref="UniqueConstraintViolationException">A unique constraint rejected the write.</exception>
    Task<int> SaveChangesAsync(CancellationToken ct);
}
