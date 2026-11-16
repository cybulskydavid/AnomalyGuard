using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure;

public static class DependencyInjection
{
    private const string ConnectionStringName = "AnomalyGuard";

    /// <summary>Registers the PostgreSQL DbContext and the persistence ports implemented on top of it.</summary>
    public static IServiceCollection AddPersistence(this IServiceCollection services)
    {
        // The connection string is read when the context is first resolved, so hosts (e.g. tests)
        // can still override configuration after this method has run.
        services.AddDbContext<AnomalyGuardDbContext>((provider, options) =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");

            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention();
        });

        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<ITransactionReadStore, TransactionReadStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        return services;
    }
}
