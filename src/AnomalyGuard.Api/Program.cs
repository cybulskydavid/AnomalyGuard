using AnomalyGuard.Api.Application;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using AnomalyGuard.Api.Infrastructure;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Infrastructure.Serialization;
using AnomalyGuard.Api.Presentation;
using AnomalyGuard.Api.Presentation.Endpoints.Analysis;
using AnomalyGuard.Api.Presentation.Endpoints.Transactions;
using AnomalyGuard.Api.Presentation.Events;
using Microsoft.OpenApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi(options => options.AddDocumentTransformer((document, _, _) =>
{
    document.Info.Title = "AnomalyGuard API";
    document.Info.Version = "v1";
    document.Info.Description =
        "Registers account transactions and exposes them with their context snapshot and analysis, and " +
        "previews the score of given features synchronously. " +
        "The transaction endpoints require the X-Tenant-Id header.";

    return Task.CompletedTask;
}).AddSchemaTransformer((schema, context, _) =>
{
    // MoneyJsonConverter hides the type from the schema generator, which would describe an amount as
    // anything. It is a JSON number; "decimal" (not the default "double") says that it is read exactly.
    if (context.JsonTypeInfo.Type == typeof(decimal))
    {
        // The preview speaks the contract between the services, which writes money as a string.
        schema.Type = context.JsonPropertyInfo?.DeclaringType is { } owner
                      && (owner == typeof(PreviewAnalysisRequest) || owner == typeof(PreviewAnalysisRequest.ProfileData))
            ? JsonSchemaType.Number | JsonSchemaType.String
            : JsonSchemaType.Number;
        schema.Format = "decimal";
    }

    // TimestampJsonConverter hides its type in the same way.
    if (context.JsonTypeInfo.Type == typeof(DateTimeOffset))
    {
        schema.Type = JsonSchemaType.String;
        schema.Format = "date-time";
    }

    return Task.CompletedTask;
}));
builder.Services.AddErrorResponses();
// The public API keeps money as JSON numbers, but reads them like the contracts do: an amount with more
// digits than a decimal holds is a 400 instead of being rounded by the default converter. Every decimal
// in the public API is a money amount. A timestamp must carry its offset.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(MoneyJsonConverter.PublicApi);
    options.SerializerOptions.Converters.Add(new TimestampJsonConverter());
});
builder.Services.AddApplication();
builder.Services.AddPersistence();
builder.Services.AddMessaging();
builder.Services.AddServiceInvocation();
builder.Services.AddTracing(builder.Configuration);

var app = builder.Build();

app.UseErrorResponses();
app.UseJsonContentTypeCheck();

if (app.Environment.IsDevelopment())
{
    // OpenAPI document at /openapi/v1.json, interactive reference at /swagger.
    app.MapOpenApi();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "AnomalyGuard API v1"));
    await DevelopmentDatabaseInitializer.MigrateAndSeedAsync(app.Services);
}

app.UseHttpsRedirection();

app.MapTransactionEndpoints();
app.MapAnalysisPreviewEndpoints();
// Probed by the sidecar (app health check): while it fails, Dapr stops delivering messages to the API.
app.MapHealthChecks("/healthz");
app.MapEventSubscribers();
app.MapDeadLetterSubscriber();

await app.RunAsync();

/// <summary>Exposes the entry point to the integration tests (WebApplicationFactory).</summary>
public partial class Program;
