using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table mapping of Analysis. The primary key on transaction_id allows one analysis per transaction and
/// the unique analysis_id detects redelivered results; together they back idempotent inserts.
/// </summary>
internal sealed class AnalysisConfiguration : IEntityTypeConfiguration<Analysis>
{
    public void Configure(EntityTypeBuilder<Analysis> builder)
    {
        builder.HasKey(a => a.TransactionId);
        builder.Property(a => a.TransactionId).ValueGeneratedNever();
        builder.Property(a => a.ModelVersion).HasMaxLength(Analysis.MaxModelVersionLength);

        builder.HasOne<Transaction>()
            .WithOne()
            .HasForeignKey<Analysis>(a => a.TransactionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BehavioralProfile>()
            .WithMany()
            .HasForeignKey(a => a.BehavioralProfileId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => a.AnalysisId).IsUnique();
    }
}
