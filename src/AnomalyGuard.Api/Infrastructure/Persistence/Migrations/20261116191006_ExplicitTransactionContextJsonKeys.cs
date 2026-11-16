using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AnomalyGuard.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExplicitTransactionContextJsonKeys : Migration
    {
        // Pascal-case keys were the C# property names; camel-case keys are the explicit storage contract.
        private static readonly string[] Keys =
        [
            "SchemaVersion",
            "TransactionsLast5Minutes",
            "TransactionsLastHour",
            "TransactionsLast24Hours",
            "AmountSpentTodaySameCurrency",
            "MinutesSinceLastTransaction",
            "IsNewMerchant",
            "CalculatedAt"
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql(RenameKeys(from: key => key, to: CamelCase));

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.Sql(RenameKeys(from: CamelCase, to: key => key));

        private static string CamelCase(string key) => char.ToLowerInvariant(key[0]) + key[1..];

        // Rebuilds the context of every row that still uses the old key names; rows already converted are skipped.
        private static string RenameKeys(Func<string, string> from, Func<string, string> to)
        {
            var pairs = string.Join(", ", Keys.Select(key => $"'{to(key)}', context -> '{from(key)}'"));

            return $"UPDATE transactions SET context = jsonb_build_object({pairs}) " +
                   $"WHERE jsonb_exists(context, '{from(Keys[0])}');";
        }
    }
}
