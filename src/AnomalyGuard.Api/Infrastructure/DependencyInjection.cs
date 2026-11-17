using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Infrastructure.Messaging;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Infrastructure.ServiceInvocation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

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
        services.AddScoped<IAnalysisRepository, AnalysisRepository>();
        services.AddScoped<ITransactionReadStore, TransactionReadStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        return services;
    }

    /// <summary>
    /// Registers the transactional outbox, its background dispatcher and the publisher that talks to the
    /// local Dapr sidecar (configuration sections "Outbox" and "Dapr").
    /// </summary>
    public static IServiceCollection AddMessaging(this IServiceCollection services)
    {
        services.AddOptions<DaprOptions>()
            .BindConfiguration(DaprOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<OutboxOptions>()
            .BindConfiguration(OutboxOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient<IMessagePublisher, DaprPublisher>((provider, client) =>
        {
            var options = provider.GetRequiredService<IOptions<DaprOptions>>().Value;
            client.BaseAddress = options.HttpEndpoint;
            client.Timeout = options.PublishTimeout;
        });

        services.AddScoped<IOutbox, EfOutbox>();
        services.AddScoped<OutboxPublisher>();
        services.AddHostedService<OutboxDispatcher>();

        return services;
    }

    /// <summary>
    /// Registers the synchronous worker call through Dapr Service Invocation (configuration sections
    /// "Preview" and "Dapr"). Needs AddMessaging, which registers the Dapr settings.
    /// </summary>
    public static IServiceCollection AddServiceInvocation(this IServiceCollection services)
    {
        services.AddOptions<PreviewOptions>()
            .BindConfiguration(PreviewOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpClient<IAnalysisPreviewClient, DaprAnalysisPreviewClient>((provider, client) =>
        {
            client.BaseAddress = provider.GetRequiredService<IOptions<DaprOptions>>().Value.HttpEndpoint;
            client.Timeout = provider.GetRequiredService<IOptions<PreviewOptions>>().Value.Timeout;
        });

        return services;
    }
}
