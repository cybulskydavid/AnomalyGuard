using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>Table mapping of the dead letters; the unique index records a redelivered one only once.</summary>
internal sealed class DeadLetterConfiguration : IEntityTypeConfiguration<DeadLetter>
{
    public void Configure(EntityTypeBuilder<DeadLetter> builder)
    {
        builder.ToTable("dead_letters");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Topic).HasMaxLength(DeadLetter.MaxTopicLength);
        builder.Property(d => d.EventId).HasMaxLength(DeadLetter.MaxEventIdLength);
        builder.HasIndex(d => new { d.Topic, d.EventId }).IsUnique();
    }
}
