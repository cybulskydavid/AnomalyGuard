namespace AnomalyGuard.Api.Application.Abstractions.Persistence;

/// <summary>Controls when the work done through the repositories during a request reaches the database.</summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Starts a database transaction that spans reads and writes, for use cases whose write depends on
    /// what they read. Disposing it without <see cref="IUnitOfWorkTransaction.CommitAsync"/> rolls back.
    /// </summary>
    Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>Writes the tracked changes; inside a transaction they become visible to others on commit.</summary>
    /// <exception cref="UniqueConstraintViolationException">A unique constraint rejected the write.</exception>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>An open database transaction; locks taken inside it are held until it is committed or disposed.</summary>
public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);
}
