namespace AnomalyGuard.Api.Domain.Tenants;

/// <summary>Lifecycle state of a tenant; only active tenants may register transactions, a suspended one can only read its own.</summary>
public enum TenantStatus
{
    Active,
    Suspended
}
