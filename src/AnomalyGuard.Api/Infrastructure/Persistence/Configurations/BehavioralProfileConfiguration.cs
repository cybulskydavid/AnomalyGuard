using System.Globalization;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table mapping of BehavioralProfile: unique version per account, at most one current version, and amount
/// statistics stored like transaction amounts.
/// </summary>
internal sealed class BehavioralProfileConfiguration : IEntityTypeConfiguration<BehavioralProfile>
{
    public void Configure(EntityTypeBuilder<BehavioralProfile> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        // Same storage and range as transaction amounts (Transaction.MaxAmount fits numeric(18,2)). The check
        // is a second line of defence behind the domain, for rows written without the application.
        builder.Property(p => p.MedianAmount).HasPrecision(18, 2);
        builder.Property(p => p.AverageAmount).HasPrecision(18, 2);
        var maxAmount = Transaction.MaxAmount.ToString(CultureInfo.InvariantCulture);
        builder.ToTable(table => table.HasCheckConstraint(
            "ck_behavioral_profiles_amount_statistics_range",
            $"median_amount >= 0 AND median_amount <= {maxAmount} AND average_amount >= 0 AND average_amount <= {maxAmount}"));

        builder.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(p => new { p.AccountId, p.Version }).IsUnique();

        // Partial unique index: any number of retired versions, but only one row with is_current = true.
        builder.HasIndex(p => p.AccountId)
            .IsUnique()
            .HasFilter("is_current")
            .HasDatabaseName("ux_behavioral_profiles_account_id_current");
    }
}
