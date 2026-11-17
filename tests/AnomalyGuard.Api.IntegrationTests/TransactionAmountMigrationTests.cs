using System.Globalization;
using AnomalyGuard.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>One PostgreSQL server shared by the migration tests; each test migrates its own database on it.</summary>
public sealed class MigrationServerFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public async Task DisposeAsync() => await _postgres.DisposeAsync();

    /// <summary>Connection string to a database that does not exist yet; the migrator creates it.</summary>
    public string ConnectionStringToNewDatabase() =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = $"migration_{Guid.NewGuid():N}" }
            .ConnectionString;
}

/// <summary>Exercises amount precision changes against historical rows, without the current domain factories.</summary>
public sealed class TransactionAmountMigrationTests(MigrationServerFixture server) : IClassFixture<MigrationServerFixture>
{
    private const string PreviousMigration = "20261116191006_ExplicitTransactionContextJsonKeys";
    private const string AmountMigration = "TransactionAmountTwoDecimalPlaces";

    // xUnit creates a new instance per test, so every test gets its own database.
    private readonly string _connectionString = server.ConnectionStringToNewDatabase();

    private AnomalyGuardDbContext CreateDbContext() => new(new DbContextOptionsBuilder<AnomalyGuardDbContext>()
        .UseNpgsql(_connectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    [Fact]
    public async Task Upgrade_preserves_valid_amounts_and_context_snapshots()
    {
        await using var db = CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        var accountId = await InsertAccountAsync(db);
        decimal[] amounts = [0.01m, 1.23m, 99999999999999.99m];
        var transactions = new List<(Guid Id, decimal Amount, string Context)>();
        foreach (var amount in amounts)
        {
            var id = await InsertTransactionAsync(db, accountId, amount);
            var context = await ReadContextAsync(db, id);
            transactions.Add((id, amount, context));
        }

        await db.GetService<IMigrator>().MigrateAsync(AmountMigration);

        Assert.Equal("numeric(18,2)", await ReadAmountTypeAsync(db));
        foreach (var transaction in transactions)
        {
            Assert.Equal(transaction.Amount, await ReadAmountAsync(db, transaction.Id));
            Assert.Equal(transaction.Context, await ReadContextAsync(db, transaction.Id));
        }
    }

    [Theory]
    [InlineData("1.2345")]
    [InlineData("0.0000")]
    public async Task Upgrade_rejects_incompatible_legacy_amount_without_changing_data_or_schema(string legacyAmount)
    {
        await using var db = CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        var accountId = await InsertAccountAsync(db);
        var id = await InsertTransactionAsync(db, accountId, decimal.Parse(legacyAmount, CultureInfo.InvariantCulture));
        var originalRow = await ReadRowAsync(db, id);
        var originalMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => db.GetService<IMigrator>().MigrateAsync(AmountMigration));

        Assert.Equal(PostgresErrorCodes.RaiseException, exception.SqlState);
        Assert.Equal("numeric(18,4)", await ReadAmountTypeAsync(db));
        Assert.Equal(originalRow, await ReadRowAsync(db, id));
        Assert.Equal(originalMigrations, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
    }

    [Fact]
    public async Task Current_schema_rejects_zero_inserted_directly_into_the_database()
    {
        await using var db = CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(AmountMigration);
        var accountId = await InsertAccountAsync(db);

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTransactionAsync(db, accountId, 0m));

        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal("numeric(18,2)", await ReadAmountTypeAsync(db));
        Assert.Equal(0, await db.Transactions.CountAsync());
    }

    [Fact]
    public async Task Downgrade_preserves_amounts_that_fit_the_previous_precision()
    {
        await using var db = CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(AmountMigration);
        var accountId = await InsertAccountAsync(db);
        const decimal amount = 99999999999999.99m;
        var id = await InsertTransactionAsync(db, accountId, amount);
        var originalContext = await ReadContextAsync(db, id);

        await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);

        Assert.Equal("numeric(18,4)", await ReadAmountTypeAsync(db));
        Assert.Equal(amount, await ReadAmountAsync(db, id));
        Assert.Equal(originalContext, await ReadContextAsync(db, id));
    }

    [Fact]
    public async Task Downgrade_rejects_amount_outside_previous_range_without_changing_data_or_schema()
    {
        await using var db = CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(AmountMigration);
        var accountId = await InsertAccountAsync(db);
        var id = await InsertTransactionAsync(db, accountId, 100000000000000m);
        var originalRow = await ReadRowAsync(db, id);
        var originalMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();

        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => db.GetService<IMigrator>().MigrateAsync(PreviousMigration));

        Assert.Equal(PostgresErrorCodes.RaiseException, exception.SqlState);
        Assert.Equal("numeric(18,2)", await ReadAmountTypeAsync(db));
        Assert.Equal(originalRow, await ReadRowAsync(db, id));
        Assert.Equal(originalMigrations, (await db.Database.GetAppliedMigrationsAsync()).ToArray());

        // A failed rollback must leave the positive-amount constraint in place as well.
        var zeroException = await Assert.ThrowsAsync<PostgresException>(
            () => InsertTransactionAsync(db, accountId, 0m));
        Assert.Equal(PostgresErrorCodes.CheckViolation, zeroException.SqlState);
    }

    private static async Task<Guid> InsertAccountAsync(AnomalyGuardDbContext db)
    {
        var tenantId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tenants (id, name, status, created_at)
            VALUES ({tenantId}, 'migration-tenant', 'Active', {now});
            INSERT INTO customers (id, tenant_id, external_customer_id, created_at)
            VALUES ({customerId}, {tenantId}, 'migration-customer', {now});
            INSERT INTO accounts (id, customer_id, external_account_id, status, created_at)
            VALUES ({accountId}, {customerId}, 'migration-account', 'Active', {now});
            """);
        return accountId;
    }

    private static async Task<Guid> InsertTransactionAsync(AnomalyGuardDbContext db, Guid accountId, decimal amount)
    {
        var id = Guid.NewGuid();
        var externalId = id.ToString();
        var now = new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);
        const string context = """
            {"schemaVersion":1,"transactionsLast5Minutes":1,"transactionsLastHour":2,
             "transactionsLast24Hours":3,"amountSpentTodaySameCurrency":12.34,
             "minutesSinceLastTransaction":4,"isNewMerchant":false,"calculatedAt":"2026-11-16T12:00:00Z"}
            """;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO transactions
                (id, account_id, external_transaction_id, amount, currency, merchant_id, occurred_at, received_at, context)
            VALUES ({id}, {accountId}, {externalId}, {amount}, 'PLN', 'migration-merchant', {now}, {now}, {context}::jsonb);
            """);
        return id;
    }

    private static Task<string> ReadAmountTypeAsync(AnomalyGuardDbContext db) => db.Database.SqlQueryRaw<string>("""
        SELECT format_type(atttypid, atttypmod) AS "Value"
        FROM pg_attribute
        WHERE attrelid = 'transactions'::regclass AND attname = 'amount'
        """).SingleAsync();

    private static Task<decimal> ReadAmountAsync(AnomalyGuardDbContext db, Guid id) => db.Database
        .SqlQuery<decimal>($"SELECT amount AS \"Value\" FROM transactions WHERE id = {id}").SingleAsync();

    private static Task<string> ReadContextAsync(AnomalyGuardDbContext db, Guid id) => db.Database
        .SqlQuery<string>($"SELECT context::text AS \"Value\" FROM transactions WHERE id = {id}").SingleAsync();

    private static Task<string> ReadRowAsync(AnomalyGuardDbContext db, Guid id) => db.Database
        .SqlQuery<string>($"SELECT row_to_json(t)::text AS \"Value\" FROM transactions t WHERE id = {id}").SingleAsync();
}
