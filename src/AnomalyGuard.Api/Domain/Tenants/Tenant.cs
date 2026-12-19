using AnomalyGuard.Api.Domain.Shared;

namespace AnomalyGuard.Api.Domain.Tenants;

/// <summary>
/// Aggregate root: an organisation using AnomalyGuard. A tenant has customers, and its accounts and
/// transactions are reached only through them (Tenant -> Customer -> Account -> Transaction).
/// </summary>
public sealed class Tenant
{
    public const int MaxNameLength = 200;

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;

    /// <summary>
    /// Only an <see cref="TenantStatus.Active"/> tenant may register transactions; a suspended one can still read
    /// its own. A registration that passed the check before the suspension was committed may still finish.
    /// </summary>
    public TenantStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    private Tenant() { } // EF Core

    /// <summary>Creates an active tenant.</summary>
    /// <exception cref="DomainException">The id is empty or the name is blank or too long.</exception>
    public static Tenant Create(Guid id, string name, DateTimeOffset createdAt) => new()
    {
        Id = Guard.NotEmpty(id, $"{nameof(Tenant)}{nameof(Id)}"),
        Name = Guard.RequiredText(name, $"{nameof(Tenant)}{nameof(Name)}", MaxNameLength),
        Status = TenantStatus.Active,
        CreatedAt = createdAt.ToUniversalTime()
    };
}
