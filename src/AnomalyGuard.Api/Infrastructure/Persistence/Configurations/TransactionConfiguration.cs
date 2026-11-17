using System.Globalization;
using AnomalyGuard.Api.Domain.Accounts;
using AnomalyGuard.Api.Domain.Shared;
using AnomalyGuard.Api.Domain.Transactions;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore;

namespace AnomalyGuard.Api.Infrastructure.Persistence.Configurations;

/// <summary>Table mapping of Transaction: jsonb context, per-account unique external id and the account history index.</summary>
internal sealed class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever();
        builder.Property(t => t.ExternalTransactionId).HasMaxLength(Guard.MaxTextLength);
        builder.Property(t => t.Amount).HasPrecision(18, Transaction.AmountDecimalPlaces);

        // Second line of defence behind the domain check, for rows written without the application.
        var maxAmount = Transaction.MaxAmount.ToString(CultureInfo.InvariantCulture);
        builder.ToTable(table => table.HasCheckConstraint(
            "ck_transactions_amount_range", $"amount > 0 AND amount <= {maxAmount}"));
        builder.Property(t => t.Currency).HasMaxLength(3).IsFixedLength();
        builder.Property(t => t.MerchantId).HasMaxLength(Guard.MaxTextLength);
        builder.Property(t => t.MerchantCategory).HasMaxLength(Guard.MaxTextLength);

        // TransactionContext is a value object: one jsonb column on the transaction row, not its own table.
        // The keys are spelled out instead of derived from the C# property names: they are a storage
        // contract, so renaming a property must not change what is read from rows already stored.
        // Changing a key here requires a data migration.
        builder.ComplexProperty(t => t.Context, context =>
        {
            context.ToJson();
            context.Property(c => c.SchemaVersion).HasJsonPropertyName("schemaVersion");
            context.Property(c => c.TransactionsLast5Minutes).HasJsonPropertyName("transactionsLast5Minutes");
            context.Property(c => c.TransactionsLastHour).HasJsonPropertyName("transactionsLastHour");
            context.Property(c => c.TransactionsLast24Hours).HasJsonPropertyName("transactionsLast24Hours");
            context.Property(c => c.AmountSpentTodaySameCurrency).HasJsonPropertyName("amountSpentTodaySameCurrency");
            context.Property(c => c.MinutesSinceLastTransaction).HasJsonPropertyName("minutesSinceLastTransaction");
            context.Property(c => c.IsNewMerchant).HasJsonPropertyName("isNewMerchant");
            context.Property(c => c.CalculatedAt).HasJsonPropertyName("calculatedAt");
        });

        builder.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(t => new { t.AccountId, t.ExternalTransactionId }).IsUnique();
        builder.HasIndex(t => new { t.AccountId, t.OccurredAt, t.Id }).IsDescending(false, true, true);
    }
}
