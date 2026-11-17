using AnomalyGuard.Api.Application.Analyses;
using AnomalyGuard.Api.Application.Analyses.CompleteAnalysis;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using AnomalyGuard.Api.Application.Transactions.CreateTransaction;

namespace AnomalyGuard.Api.Application;

public static class DependencyInjection
{
    /// <summary>Registers the use-case handlers; they are resolved directly, without a mediator.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // Validated at startup, so a missing or invalid setting stops the app instead of the first request.
        services.AddOptions<AnalysisOptions>()
            .BindConfiguration(AnalysisOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<CreateTransactionHandler>();
        services.AddScoped<CompleteAnalysisHandler>();
        services.AddScoped<PreviewAnalysisHandler>();

        return services;
    }
}
