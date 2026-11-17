using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table mapping of AnalysisRequest: one row per transaction, looked up by analysis_id when a result
/// arrives.
/// </summary>
internal sealed class AnalysisRequestConfiguration : IEntityTypeConfiguration<AnalysisRequest>
{
    public void Configure(EntityTypeBuilder<AnalysisRequest> builder)
    {
        builder.HasKey(r => r.TransactionId);
        builder.Property(r => r.TransactionId).ValueGeneratedNever();
        builder.Property(r => r.ModelVersion).HasMaxLength(Analysis.MaxModelVersionLength);

        builder.HasOne<Transaction>()
            .WithOne()
            .HasForeignKey<AnalysisRequest>(r => r.TransactionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<BehavioralProfile>()
            .WithMany()
            .HasForeignKey(r => r.BehavioralProfileId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.AnalysisId).IsUnique();
    }
}
