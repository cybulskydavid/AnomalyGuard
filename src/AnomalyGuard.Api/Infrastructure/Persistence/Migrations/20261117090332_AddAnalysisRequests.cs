using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnomalyGuard.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAnalysisRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "analysis_requests",
                columns: table => new
                {
                    transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    analysis_id = table.Column<Guid>(type: "uuid", nullable: false),
                    behavioral_profile_id = table.Column<Guid>(type: "uuid", nullable: true),
                    model_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    feature_schema_version = table.Column<int>(type: "integer", nullable: false),
                    profile_was_stale = table.Column<bool>(type: "boolean", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_analysis_requests", x => x.transaction_id);
                    table.ForeignKey(
                        name: "fk_analysis_requests_behavioral_profiles_behavioral_profile_id",
                        column: x => x.behavioral_profile_id,
                        principalTable: "behavioral_profiles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_analysis_requests_transactions_transaction_id",
                        column: x => x.transaction_id,
                        principalTable: "transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_analysis_requests_analysis_id",
                table: "analysis_requests",
                column: "analysis_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_analysis_requests_behavioral_profile_id",
                table: "analysis_requests",
                column: "behavioral_profile_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "analysis_requests");
        }
    }
}
