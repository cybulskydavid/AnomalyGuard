using AnomalyGuard.Api.Application.Abstractions.Persistence;
using AnomalyGuard.Api.Application.Transactions.CreateTransaction;
using AnomalyGuard.Api.Application.Transactions.GetTransaction;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AnomalyGuard.Api.Presentation.Endpoints.Transactions;

/// <summary>JSON body returned with 201 Created.</summary>
public sealed record CreateTransactionResponse(Guid TransactionId);

/// <summary>
/// HTTP adapter for transactions: reads the tenant, calls the application layer and maps its result
/// to a status code.
/// </summary>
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
                "context snapshot calculated from the account's earlier transactions, and requests its analysis " +
                "asynchronously; the response does not wait for it. Returns 403 for an account of the " +
                "calling tenant while that tenant is suspended, 404 for an unknown account and for an account of another tenant, and 409 for a closed account or a repeated " +
                "externalTransactionId.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType);

        group.MapGet("/{transactionId:guid}", GetAsync)
            .WithName(GetTransactionRoute)
            .WithSummary("Get a transaction")
            .WithDescription(
                "Returns the transaction with its context snapshot and its analysis, which stays null until the " +
                "result has arrived. Returns 404 when the transaction does not exist or " +
                "belongs to another tenant. A suspended tenant can still read its own transactions.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<Results<CreatedAtRoute<CreateTransactionResponse>, ProblemHttpResult>> CreateAsync(
        CreateTransactionCommand command,
        HttpContext httpContext,
        CreateTransactionHandler handler,
        CancellationToken cancellationToken)
    {
        if (!httpContext.TryGetTenantId(out var tenantId))
            return MissingTenant();

        var result = await handler.HandleAsync(tenantId, command, cancellationToken);

        return result switch
        {
            CreateTransactionResult.Created created => TypedResults.CreatedAtRoute(
                new CreateTransactionResponse(created.TransactionId),
                GetTransactionRoute,
                new { transactionId = created.TransactionId }),
            CreateTransactionResult.AccountNotFound => TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound, title: "Account not found."),
            CreateTransactionResult.TenantSuspended => TypedResults.Problem(
                statusCode: StatusCodes.Status403Forbidden, title: "Tenant is suspended."),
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
