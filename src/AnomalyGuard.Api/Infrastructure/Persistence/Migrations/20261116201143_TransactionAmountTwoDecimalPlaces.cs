using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnomalyGuard.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TransactionAmountTwoDecimalPlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Protect immutable facts: narrowing the scale must never round existing amounts.
            // Keep the lock until ALTER completes so concurrent writes cannot bypass this check.
            migrationBuilder.Sql("""
                LOCK TABLE transactions IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM transactions
                        WHERE NOT (amount > 0 AND amount <= 9999999999999999.99
                                   AND amount = trunc(amount, 2))) THEN
                        RAISE EXCEPTION 'Cannot migrate transactions.amount to numeric(18,2): existing amounts are non-positive or cannot be represented exactly. Resolve these rows explicitly before retrying.';
                    END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<decimal>(
                name: "amount",
                table: "transactions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4);

            migrationBuilder.AddCheckConstraint(
                name: "ck_transactions_amount_range",
                table: "transactions",
                sql: "amount > 0 AND amount <= 9999999999999999.99");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // numeric(18,4) has fewer integer digits than numeric(18,2).
            migrationBuilder.Sql("""
                LOCK TABLE transactions IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM transactions WHERE amount >= 100000000000000) THEN
                        RAISE EXCEPTION 'Cannot revert transactions.amount to numeric(18,4): existing amounts exceed its range.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_transactions_amount_range",
                table: "transactions");

            migrationBuilder.AlterColumn<decimal>(
                name: "amount",
                table: "transactions",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2);
        }
    }
}
