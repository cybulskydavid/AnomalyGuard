using AnomalyGuard.Api.Application;
using AnomalyGuard.Api.Infrastructure;
using AnomalyGuard.Api.Infrastructure.Persistence;
using AnomalyGuard.Api.Presentation.Endpoints.Analysis;
using AnomalyGuard.Api.Presentation.Endpoints.Transactions;
using AnomalyGuard.Api.Presentation.Events;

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
}));
builder.Services.AddProblemDetails();
builder.Services.AddApplication();
builder.Services.AddPersistence();
builder.Services.AddMessaging();
builder.Services.AddServiceInvocation();

var app = builder.Build();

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
app.MapEventSubscribers();

app.Run();

/// <summary>Exposes the entry point to the integration tests (WebApplicationFactory).</summary>
public partial class Program;
