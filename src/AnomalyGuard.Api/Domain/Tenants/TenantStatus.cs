namespace AnomalyGuard.Api.Domain.Tenants;

/// <summary>Lifecycle state of a tenant; only active tenants may register transactions.</summary>
public enum TenantStatus
{
    Active,
    Suspended
}
