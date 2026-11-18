using System.Text.RegularExpressions;
using Npgsql;

namespace AnomalyGuard.Api.Infrastructure.Persistence;

/// <summary>
/// Names a traced SQL command after its statements and tables, e.g. "SELECT accounts" or, for the batch
/// EF Core sends when a transaction is registered, "INSERT outbox_messages, transactions,
/// analysis_requests", instead of Npgsql's default "postgresql" for every command. The full SQL is still
/// in the span's attributes.
/// </summary>
internal static partial class SqlSpanName
{
    public static string? For(NpgsqlCommand command)
    {
        var statements = Statement().Matches(command.CommandText);
        if (statements.Count == 0)
            return FirstKeyword().Match(command.CommandText) is { Success: true } keyword
                ? keyword.Groups["keyword"].Value.ToUpperInvariant() // e.g. SAVEPOINT; null keeps Npgsql's default
                : null;

        // Consecutive statements with the same verb share it: "INSERT a, b" rather than "INSERT a; INSERT b".
        var parts = new List<string>();
        string? previousVerb = null;
        foreach (Match statement in statements)
        {
            var verb = statement.Groups["verb"].Value.ToUpperInvariant();
            var table = statement.Groups["table"].Value;
            if (verb == previousVerb)
                parts[^1] += $", {table}";
            else
                parts.Add($"{verb} {table}");
            previousVerb = verb;
        }

        return string.Join("; ", parts);
    }

    // Each statement of the command (at the start or after a semicolon). For SELECT the first FROM
    // followed by a table name; a FROM followed by a subquery is skipped.
    [GeneratedRegex("""
        (?:\A|;)\s*(?:
            (?<verb>INSERT)\s+INTO\s+"?(?<table>\w+)
          | (?<verb>UPDATE)\s+"?(?<table>\w+)
          | (?<verb>DELETE)\s+FROM\s+"?(?<table>\w+)
          | (?<verb>SELECT)\b[^;]*?\bFROM\s+"?(?<table>\w+)
        )
        """, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Statement();

    [GeneratedRegex(@"\A\s*(?<keyword>[A-Za-z]+)")]
    private static partial Regex FirstKeyword();
}
