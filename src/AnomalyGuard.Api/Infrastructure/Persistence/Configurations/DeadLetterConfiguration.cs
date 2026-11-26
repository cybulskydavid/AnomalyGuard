using AnomalyGuard.Api.Infrastructure.Messaging.DeadLetters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table mapping of the dead letters; the unique index on the key records a redelivered one only once, and the
/// index on received_at lets the cleanup find the oldest ones.
/// </summary>
internal sealed class DeadLetterConfiguration : IEntityTypeConfiguration<DeadLetter>
{
    public void Configure(EntityTypeBuilder<DeadLetter> builder)
    {
        builder.ToTable("dead_letters");
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        // Topic, source and id are kept in full (text); the unique index is on their hash, see DeadLetter.Key.
        builder.Property(d => d.Key).HasMaxLength(64).IsFixedLength();
        builder.HasIndex(d => d.Key).IsUnique();

        // The cleanup takes the oldest dead letters from this one, a batch at a time (DeadLetterCleaner).
        builder.HasIndex(d => d.ReceivedAt);
    }
}
