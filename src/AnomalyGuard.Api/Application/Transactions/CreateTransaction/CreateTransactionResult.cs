namespace AnomalyGuard.Api.Application.Transactions.CreateTransaction;

/// <summary>Closed set of outcomes of registering a transaction; the endpoint maps each to an HTTP status.</summary>
public abstract record CreateTransactionResult
{
    private CreateTransactionResult() { }

    public sealed record Created(Guid TransactionId) : CreateTransactionResult;

    /// <summary>Unknown account or an account of another tenant; deliberately indistinguishable.</summary>
    public sealed record AccountNotFound : CreateTransactionResult;

    /// <summary>The account is the caller's own, but the caller is suspended and may only read.</summary>
    public sealed record TenantSuspended : CreateTransactionResult;

    public sealed record AccountNotActive : CreateTransactionResult;

    public sealed record DuplicateExternalTransactionId : CreateTransactionResult;

    public sealed record Invalid(string Reason) : CreateTransactionResult;
}
