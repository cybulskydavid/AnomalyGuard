using AnomalyGuard.Api.Domain.Accounts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>Table mapping of BehavioralProfile: unique version per account and at most one current version.</summary>
internal sealed class BehavioralProfileConfiguration : IEntityTypeConfiguration<BehavioralProfile>
{
    public void Configure(EntityTypeBuilder<BehavioralProfile> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.MedianAmount).HasPrecision(18, 4);
        builder.Property(p => p.AverageAmount).HasPrecision(18, 4);

        builder.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(p => new { p.AccountId, p.Version }).IsUnique();

        // Partial unique index: any number of retired versions, but only one row with is_current = true.
        builder.HasIndex(p => p.AccountId)
            .IsUnique()
            .HasFilter("is_current")
            .HasDatabaseName("ux_behavioral_profiles_account_id_current");
    }
}
