using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Transactions.CreateTransaction;
using AnomalyGuard.Api.Application.Transactions.GetTransaction;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Endpoints.Transactions;

/// <summary>JSON body of POST /transactions. Strings are nullable so missing fields reach domain validation instead of failing binding.</summary>
public sealed record CreateTransactionRequest(
    Guid AccountId,
    string? ExternalTransactionId,
    decimal Amount,
    string? Currency,
    string? MerchantId,
    string? MerchantCategory,
    DateTimeOffset OccurredAt);

/// <summary>JSON body returned with 201 Created.</summary>
public sealed record CreateTransactionResponse(Guid TransactionId);

/// <summary>HTTP adapter for transactions: reads the tenant, calls the application layer and maps its result to a status code.</summary>
public static class TransactionEndpoints
{
    private const string GetTransactionRoute = "GetTransaction";

    /// <summary>Maps POST /transactions and GET /transactions/{transactionId}.</summary>
    public static IEndpointRouteBuilder MapTransactionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/transactions").WithTags("Transactions").RequireTenantHeaderInOpenApi();

        // Success responses are described by the typed return values; a problem result does not carry
        // its status code in the type, so the error statuses are declared here for OpenAPI.
        group.MapPost("/", CreateAsync)
            .WithSummary("Register a transaction")
            .WithDescription(
                "Stores an immutable transaction on an active account of the calling tenant, together with a " +
                "context snapshot calculated from the account's earlier transactions. Returns 404 for an unknown " +
                "account and for an account of another tenant, and 409 for a closed account or a repeated " +
                "externalTransactionId.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/{transactionId:guid}", GetAsync)
            .WithName(GetTransactionRoute)
            .WithSummary("Get a transaction")
            .WithDescription(
                "Returns the transaction with its context snapshot. Returns 404 when it does not exist or " +
                "belongs to another tenant.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<Results<CreatedAtRoute<CreateTransactionResponse>, ProblemHttpResult>> CreateAsync(
        CreateTransactionRequest request,
        HttpContext httpContext,
        CreateTransactionHandler handler,
        CancellationToken cancellationToken)
    {
        if (!httpContext.TryGetTenantId(out var tenantId))
            return MissingTenant();

        var command = new CreateTransactionCommand(
            tenantId,
            request.AccountId,
            request.ExternalTransactionId ?? string.Empty,
            request.Amount,
            request.Currency ?? string.Empty,
            request.MerchantId ?? string.Empty,
            request.MerchantCategory,
            request.OccurredAt);

        var result = await handler.HandleAsync(command, cancellationToken);

        return result switch
        {
            CreateTransactionResult.Created created => TypedResults.CreatedAtRoute(
                new CreateTransactionResponse(created.TransactionId),
                GetTransactionRoute,
                new { transactionId = created.TransactionId }),
            CreateTransactionResult.AccountNotFound => TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "Account not found."),
            CreateTransactionResult.AccountNotActive => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict, title: "Account is not active."),
            CreateTransactionResult.DuplicateExternalTransactionId => TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "A transaction with this externalTransactionId already exists for the account."),
            CreateTransactionResult.Invalid invalid => TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest, title: "Invalid transaction.", detail: invalid.Reason),
            _ => throw new InvalidOperationException($"Unhandled result {result.GetType().Name}.")
        };
    }

    // A plain read has no use-case logic, so the endpoint queries the read store directly.
    private static async Task<Results<Ok<TransactionDto>, ProblemHttpResult>> GetAsync(
        Guid transactionId,
        HttpContext httpContext,
        ITransactionReadStore readStore,
        CancellationToken cancellationToken)
    {
        if (!httpContext.TryGetTenantId(out var tenantId))
            return MissingTenant();

        var transaction = await readStore.GetForTenantAsync(transactionId, tenantId, cancellationToken);

        return transaction is null
            ? TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Transaction not found.")
            : TypedResults.Ok(transaction);
    }

    private static ProblemHttpResult MissingTenant() => TypedResults.Problem(
        statusCode: StatusCodes.Status401Unauthorized,
        title: $"A valid {TenantHeader.Name} header is required.");
}
