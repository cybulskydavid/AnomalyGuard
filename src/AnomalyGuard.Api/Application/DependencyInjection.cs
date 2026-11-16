using AnomalyGuard.Api.Application.Transactions.CreateTransaction;

namespace AnomalyGuard.Api.Application;

public static class DependencyInjection
{
    /// <summary>Registers the use-case handlers; they are resolved directly, without a mediator.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<CreateTransactionHandler>();

        return services;
    }
}
