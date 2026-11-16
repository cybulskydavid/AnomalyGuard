using AnomalyGuard.Api.Domain.Customers;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Tenants;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>Table mapping, keys and constraints of Customer.</summary>
internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.ExternalCustomerId).HasMaxLength(Guard.MaxTextLength);

        builder.HasOne<Tenant>().WithMany().HasForeignKey(c => c.TenantId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(c => new { c.TenantId, c.ExternalCustomerId }).IsUnique();
    }
}
