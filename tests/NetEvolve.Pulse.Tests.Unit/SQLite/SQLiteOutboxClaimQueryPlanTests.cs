namespace NetEvolve.Pulse.Tests.Unit.SQLite;

using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Outbox;
using SQLitePCL;
using TUnit.Core;

/// <summary>
/// The pending claim runs every polling cycle, so its cost must not grow with the number of completed rows.
/// </summary>
[TestGroup("SQLite")]
public sealed class SQLiteOutboxClaimQueryPlanTests
{
    [Test]
    public async Task GetPending_ClaimStatement_DoesNotScanTheWholeTable(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = $"Data Source=plan_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await CreateShippedSchemaAsync(connection, cancellationToken).ConfigureAwait(false);

        var repository = new SQLiteOutboxRepository(
            Options.Create(
                new OutboxOptions
                {
                    ConnectionString = connectionString,
                    Schema = null,
                    EnableWalMode = false,
                }
            ),
            TimeProvider.System
        );
        var sql = (string)
            typeof(SQLiteOutboxRepository)
                .GetField("_getPendingSql", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(repository)!;

        // Unbound parameters are NULL, which does not change the plan.
        var plan = Query(connection, "EXPLAIN QUERY PLAN " + sql);

        // The partial index holds only Pending and Processing rows and already delivers them in CreatedAt order.
        var text = string.Join(" | ", plan);
        _ = await Assert.That(text).Contains("USING INDEX IX_OutboxMessage_Claim_CreatedAt");
        _ = await Assert.That(text).DoesNotContain("USE TEMP B-TREE");
    }

    /// <summary>Runs the statements which Scripts/001_CreateOutboxTable.sql generates with its default names.</summary>
    private static async Task CreateShippedSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var script = await File.ReadAllTextAsync(
                Path.Combine(AppContext.BaseDirectory, "SQLite.Outbox.sql"),
                cancellationToken
            )
            .ConfigureAwait(false);
        var start = script.IndexOf(".output outbox.schema.tmp.sql", StringComparison.Ordinal);
        var end = script.IndexOf(".output stdout", StringComparison.Ordinal);
        // The first part is the ".output" directive itself.
        var generators = script[start..end].Split("SELECT ").Skip(1);

        foreach (var generator in generators)
        {
            _ = Query(connection, Query(connection, "SELECT " + generator).Single());
        }
    }

    /// <summary>Returns the last column of every row of <paramref name="sql"/>.</summary>
    private static List<string> Query(SqliteConnection connection, string sql)
    {
        var rows = new List<string>();
        var result = raw.sqlite3_exec(
            connection.Handle,
            sql,
            (_, values, _) =>
            {
                rows.Add(values[^1]);
                return 0;
            },
            null,
            out _
        );
        SqliteException.ThrowExceptionForRC(result, connection.Handle);

        return rows;
    }
}
