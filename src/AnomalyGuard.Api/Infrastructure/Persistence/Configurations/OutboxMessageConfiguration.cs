using AnomalyGuard.Api.Infrastructure.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>Table mapping of the outbox; partial indexes keep finding unsent messages, and expired sent ones, cheap.</summary>
internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Topic).HasMaxLength(OutboxMessage.MaxTopicLength);
        builder.Property(m => m.Payload).HasColumnType("jsonb");
        builder.Property(m => m.LastError).HasMaxLength(OutboxMessage.MaxErrorLength);
        builder.Property(m => m.TraceParent).HasMaxLength(OutboxMessage.MaxTraceParentLength);

        builder.HasIndex(m => m.NextAttemptAt)
            .HasFilter("published_at IS NULL")
            .HasDatabaseName("ix_outbox_messages_unpublished");

        // The cleanup takes the oldest sent messages from this one, a batch at a time (OutboxCleaner).
        builder.HasIndex(m => m.PublishedAt)
            .HasFilter("published_at IS NOT NULL")
            .HasDatabaseName("ix_outbox_messages_published");
    }
}
