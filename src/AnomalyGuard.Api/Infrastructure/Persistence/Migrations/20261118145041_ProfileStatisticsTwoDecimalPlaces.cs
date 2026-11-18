using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnomalyGuard.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProfileStatisticsTwoDecimalPlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Profile statistics move to the precision of transaction amounts. Narrowing the scale must not
            // round existing values silently: the migration stops instead. The lock keeps concurrent writes
            // out until the columns are altered.
            migrationBuilder.Sql("""
                LOCK TABLE behavioral_profiles IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM behavioral_profiles
                        WHERE median_amount < 0 OR average_amount < 0
                           OR median_amount <> trunc(median_amount, 2)
                           OR average_amount <> trunc(average_amount, 2)) THEN
                        RAISE EXCEPTION 'Cannot migrate behavioral profile statistics to numeric(18,2): some values are negative or have more than two decimal places. Resolve these rows explicitly before retrying.';
                    END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<decimal>(
                name: "median_amount",
                table: "behavioral_profiles",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4);

            migrationBuilder.AlterColumn<decimal>(
                name: "average_amount",
                table: "behavioral_profiles",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,4)",
                oldPrecision: 18,
                oldScale: 4);

            migrationBuilder.AddCheckConstraint(
                name: "ck_behavioral_profiles_amount_statistics_range",
                table: "behavioral_profiles",
                sql: "median_amount >= 0 AND median_amount <= 9999999999999999.99 AND average_amount >= 0 AND average_amount <= 9999999999999999.99");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_behavioral_profiles_amount_statistics_range",
                table: "behavioral_profiles");

            // numeric(18,4) holds fewer whole digits than numeric(18,2); stop rather than fail halfway.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM behavioral_profiles
                        WHERE median_amount > 99999999999999.9999 OR average_amount > 99999999999999.9999) THEN
                        RAISE EXCEPTION 'Cannot revert behavioral profile statistics to numeric(18,4): some values are too large.';
                    END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<decimal>(
                name: "median_amount",
                table: "behavioral_profiles",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "numeric(18,2)",
                oldPrecision: 18,
                oldScale: 2);

            migrationBuilder.AlterColumn<decimal>(
                name: "average_amount",
                table: "behavioral_profiles",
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
