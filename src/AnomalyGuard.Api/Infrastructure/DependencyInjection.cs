using AnomalyGuard.Api.Application.Abstractions.Messaging;
using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Infrastructure.Messaging;
using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Infrastructure.ServiceInvocation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;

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
            options.UseNpgsql(ConnectionString(provider), npgsql => npgsql.ConfigureDataSource(dataSource =>
                    dataSource.ConfigureTracing(tracing => tracing.ConfigureCommandSpanNameProvider(SqlSpanName.For))))
                .UseSnakeCaseNamingConvention();
        });

        services.AddScoped<ITransactionRepository, TransactionRepository>();
        services.AddScoped<IAccountRepository, AccountRepository>();
        services.AddScoped<IAnalysisRepository, AnalysisRepository>();
        services.AddScoped<ITransactionReadStore, TransactionReadStore>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        // Behind /healthz, which the sidecar probes, waiting 2.5 s (--app-health-probe-timeout in
        // compose.yaml). The check limits itself to about 2 s (see DatabaseHealthCheck); the registration's
        // time limit is only a token, which opening a connection does not observe.
        services.AddHealthChecks().Add(new HealthCheckRegistration(
            "database", provider => new DatabaseHealthCheck(ConnectionString(provider)),
            failureStatus: null, tags: null, timeout: TimeSpan.FromSeconds(2)));

        return services;
    }

    private static string ConnectionString(IServiceProvider provider) =>
        provider.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
        ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");

    /// <summary>
    /// Registers the transactional outbox, its background dispatcher and the publisher that talks to the
    /// local Dapr sidecar, the cleanups, and the recording of dead letters (configuration sections "Outbox",
    /// "Outbox:Cleanup", "DeadLetters" and "Dapr").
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
        services.AddOptions<OutboxCleanupOptions>()
            .BindConfiguration(OutboxCleanupOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddOptions<DeadLetterOptions>()
            .BindConfiguration(DeadLetterOptions.SectionName)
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
        services.AddScoped<OutboxCleaner>();
        services.AddHostedService<OutboxCleanup>();
        services.AddScoped<IDeadLetterStore, DeadLetterStore>();
        services.AddScoped<DeadLetterCleaner>();
        services.AddHostedService<DeadLetterCleanup>();

        return services;
    }

    /// <summary>
    /// OpenTelemetry tracing, exported over OTLP when OTEL_EXPORTER_OTLP_ENDPOINT is set. Compose sets it,
    /// with OTEL_SERVICE_NAME and OTEL_EXPORTER_OTLP_PROTOCOL; the SDK reads all three itself. Without it
    /// nothing is collected, e.g. in the tests or when the API runs from the IDE without the stack.
    /// </summary>
    public static IServiceCollection AddTracing(this IServiceCollection services, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
            return services;

        services.AddOpenTelemetry().WithTracing(tracing => tracing
            // Incoming requests, including the deliveries from the sidecar, which carry the trace context
            // the publisher's sidecar put into the CloudEvent; see IsTraced for what is left out.
            .AddAspNetCoreInstrumentation(options => options.Filter = context => IsTraced(context.Request.Path))
            // Calls to the sidecar. The traceparent header lets Dapr continue the trace, and tells it that
            // the trace is sampled: Dapr follows the caller's decision.
            .AddHttpClientInstrumentation()
            // The SQL statements, which Npgsql reports itself.
            .AddSource("Npgsql")
            // The outbox publishing, as part of the trace of the request that wrote the message.
            .AddSource(OutboxPublisher.ActivitySourceName)
            .AddOtlpExporter());

        return services;
    }

    /// <summary>
    /// Whether an incoming request gets a trace. Left out, as noise around the requests that matter: the
    /// sidecar's health probes (/healthz, every few seconds), its startup calls to /dapr/config and
    /// /dapr/subscribe (the app has neither, 404), and the API reference with its document (/swagger,
    /// /openapi), which would otherwise add traces every time someone opens it during the demo.
    /// </summary>
    internal static bool IsTraced(PathString path) =>
        !path.StartsWithSegments("/healthz") && !path.StartsWithSegments("/dapr")
        && !path.StartsWithSegments("/swagger") && !path.StartsWithSegments("/openapi");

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
