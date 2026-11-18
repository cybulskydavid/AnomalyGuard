using AnomalyGuard.Api.Infrastructure.Persistence;
using Npgsql;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Names of the traced SQL commands, from statements EF Core and the repositories send.</summary>
public sealed class SqlSpanNameTests
{
    [Theory]
    [InlineData("SELECT a.id, a.status FROM accounts AS a WHERE a.id = @p0", "SELECT accounts")]
    [InlineData( // the account lock, wrapped by EF Core: the FROM before the subquery is skipped
        "SELECT a.id FROM ( SELECT a.* FROM accounts AS a JOIN customers AS c ON c.id = a.customer_id FOR NO KEY UPDATE OF a ) AS a LIMIT 2",
        "SELECT accounts")]
    [InlineData("SELECT EXISTS ( SELECT 1 FROM customers AS c WHERE c.id = @p0)", "SELECT customers")]
    [InlineData( // registering a transaction: one batch, the outbox row together with the data
        "INSERT INTO outbox_messages (id) VALUES (@p0); INSERT INTO transactions (id) VALUES (@p1);\nINSERT INTO analysis_requests (id) VALUES (@p2);",
        "INSERT outbox_messages, transactions, analysis_requests")]
    [InlineData("UPDATE outbox_messages SET published_at = @p0 WHERE id = @p1;\nINSERT INTO analyses (id) VALUES (@p2);",
        "UPDATE outbox_messages; INSERT analyses")]
    [InlineData("DELETE FROM \"outbox_messages\" WHERE id = @p0", "DELETE outbox_messages")]
    [InlineData("SAVEPOINT \"__EFSavePoint\";", "SAVEPOINT")]
    public void Names_the_statements_and_their_tables(string sql, string expected)
    {
        using var command = new NpgsqlCommand(sql);

        Assert.Equal(expected, SqlSpanName.For(command));
    }

    [Fact]
    public void Command_without_a_keyword_keeps_the_default_name()
    {
        using var command = new NpgsqlCommand("");

        Assert.Null(SqlSpanName.For(command));
    }
}
