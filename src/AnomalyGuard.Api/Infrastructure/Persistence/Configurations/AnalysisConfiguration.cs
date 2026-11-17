using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table mapping of Analysis. The primary key on transaction_id allows one analysis per transaction, so
/// a redelivered result that races past the existence check fails here and is acknowledged as a
/// duplicate. analysis_id is unique as on analysis_requests; the analysis keeps its own copy of the pinned
/// values, so it stays complete even if requests are cleaned up later.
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
