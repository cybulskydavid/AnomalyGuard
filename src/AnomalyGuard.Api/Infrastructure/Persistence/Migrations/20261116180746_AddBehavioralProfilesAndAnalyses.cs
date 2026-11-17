using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnomalyGuard.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBehavioralProfilesAndAnalyses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "behavioral_profiles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    is_current = table.Column<bool>(type: "boolean", nullable: false),
                    median_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    average_amount = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    average_daily_transactions = table.Column<double>(type: "double precision", nullable: false),
                    window_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    window_to = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    calculated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_behavioral_profiles", x => x.id);
                    table.ForeignKey(
                        name: "fk_behavioral_profiles_accounts_account_id",
                        column: x => x.account_id,
                        principalTable: "accounts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "analyses",
                columns: table => new
                {
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    analysis_id = table.Column<Guid>(type: "uuid", nullable: false),
                    behavioral_profile_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_anomaly = table.Column<bool>(type: "boolean", nullable: false),
                    anomaly_score = table.Column<double>(type: "double precision", nullable: false),
                    model_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    feature_schema_version = table.Column<int>(type: "integer", nullable: false),
                    profile_was_stale = table.Column<bool>(type: "boolean", nullable: false),
                    analyzed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_analyses", x => x.transaction_id);
                    table.ForeignKey(
                        name: "fk_analyses_behavioral_profiles_behavioral_profile_id",
                        column: x => x.behavioral_profile_id,
                        principalTable: "behavioral_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_analyses_transactions_transaction_id",
                        column: x => x.transaction_id,
                        principalTable: "transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_analyses_analysis_id",
                table: "analyses",
                column: "analysis_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_analyses_behavioral_profile_id",
                table: "analyses",
                column: "behavioral_profile_id");

            migrationBuilder.CreateIndex(
                name: "ix_behavioral_profiles_account_id_version",
                table: "behavioral_profiles",
                columns: new[] { "account_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_behavioral_profiles_account_id_current",
                table: "behavioral_profiles",
                column: "account_id",
                unique: true,
                filter: "is_current");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "analyses");

            migrationBuilder.DropTable(
                name: "behavioral_profiles");
        }
    }
}
