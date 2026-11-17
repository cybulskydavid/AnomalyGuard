namespace AnomalyGuard.Api.Domain.Accounts;

/// <summary>Lifecycle state of an account; only active accounts accept new transactions.</summary>
public enum AccountStatus
{
    Active,
    Closed
}
