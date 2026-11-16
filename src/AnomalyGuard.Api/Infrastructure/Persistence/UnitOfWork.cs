using AnomalyGuard.Api.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>Saves the DbContext and translates PostgreSQL unique violations into the application-level exception.</summary>
public sealed class UnitOfWork(AnomalyGuardDbContext dbContext) : IUnitOfWork
{
    public async Task<int> SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            return await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        } postgres)
        {
            throw new UniqueConstraintViolationException(postgres.ConstraintName, ex);
        }
    }
}
