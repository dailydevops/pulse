namespace NetEvolve.Pulse.Tests.Unit.SQLite;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Audit;
using NetEvolve.Pulse.DeadLetter;
using NetEvolve.Pulse.Extensibility.Audit;
using NetEvolve.Pulse.Extensibility.DeadLetter;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Idempotency;
using NetEvolve.Pulse.Outbox;
using NetEvolve.Pulse.Tests.Unit.EntityFramework;
using SQLitePCL;
using TUnit.Core;

/// <summary>
/// The Entity Framework README promises a schema that is interchangeable with the ADO.NET providers.
/// </summary>
[TestGroup("SQLite")]
public sealed class SQLiteEntityFrameworkSchemaInterchangeabilityTests
{
    [Test]
    public async Task MessageWrittenByEntityFramework_IsReadByAdoNetRepository(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = $"Data Source=interop_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var context = CreateContext(connectionString);
        _ = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        var message = CreateMessage();

        using var entityFramework = CreateEntityFrameworkRepository(context);
        await entityFramework.AddAsync(message, cancellationToken).ConfigureAwait(false);

        var pending = await CreateAdoRepository(connectionString)
            .GetPendingAsync(10, cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(pending).Count().IsEqualTo(1);
        _ = await Assert.That(pending[0].CreatedAt).IsEqualTo(message.CreatedAt);
    }

    [Test]
    public async Task MessageWrittenByAdoNet_IsCompletableByEntityFrameworkRepository(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = $"Data Source=interop_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keepAlive = new SqliteConnection(connectionString);
        await keepAlive.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var context = CreateContext(connectionString);
        _ = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        var message = CreateMessage();

        await CreateAdoRepository(connectionString).AddAsync(message, cancellationToken).ConfigureAwait(false);

        using var entityFramework = CreateEntityFrameworkRepository(context);
        var pending = await entityFramework.GetPendingAsync(10, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(pending).Count().IsEqualTo(1);
        _ = await Assert.That(pending[0].Id).IsEqualTo(message.Id);
        _ = await Assert.That(pending[0].CreatedAt).IsEqualTo(message.CreatedAt);
    }

    [Test]
    public async Task AuditRecordWrittenByEntityFramework_IsReadByAdoNet(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = NewDatabase();
        await using var keepAlive = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var context = new TestAuditStoreDbContext(
            new DbContextOptionsBuilder<TestAuditStoreDbContext>().UseSqlite(connectionString).Options
        );
        _ = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        var record = new AuditRecord
        {
            Id = Guid.NewGuid(),
            CommandType = "Command",
            OccurredAt = new DateTimeOffset(2027, 1, 1, 12, 0, 0, 500, TimeSpan.Zero),
        };

        await new EntityFrameworkAuditStore<TestAuditStoreDbContext>(context)
            .RecordAsync(record, cancellationToken)
            .ConfigureAwait(false);

        var read = await new SQLiteAuditManagement(
            Options.Create(new AuditStoreOptions { ConnectionString = connectionString })
        )
            .GetByIdAsync(record.Id, cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(read!.OccurredAt).IsEqualTo(record.OccurredAt);
    }

    [Test]
    public async Task CommandDeadLetterWrittenByAdoNet_IsReadByEntityFramework(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = NewDatabase();
        await using var keepAlive = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var context = new TestCommandDeadLetterDbContext(
            new DbContextOptionsBuilder<TestCommandDeadLetterDbContext>().UseSqlite(connectionString).Options
        );
        _ = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);

        await new SQLiteCommandDeadLetterStore(
            Options.Create(new CommandDeadLetterOptions { ConnectionString = connectionString }),
            TimeProvider.System
        )
            .StoreAsync("Command", "{}", new InvalidOperationException("boom"), cancellationToken)
            .ConfigureAwait(false);

        var entry = await context.CommandDeadLetterEntries.SingleAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var found = await context
            .CommandDeadLetterEntries.AnyAsync(e => e.Id == entry.Id && e.OccurredAt <= now, cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(found).IsTrue();
    }

    [Test]
    public async Task IdempotencyKeyWrittenByEntityFramework_IsReadByAdoNet(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = NewDatabase();
        await using var keepAlive = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        await using var context = new TestIdempotencyDbContext(
            new DbContextOptionsBuilder<TestIdempotencyDbContext>().UseSqlite(connectionString).Options
        );
        _ = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        var createdAt = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        await new EntityFrameworkIdempotencyKeyRepository<TestIdempotencyDbContext>(context)
            .StoreAsync("key", createdAt, cancellationToken)
            .ConfigureAwait(false);

        var exists = await new SQLiteIdempotencyKeyRepository(
            Options.Create(new IdempotencyKeyOptions { ConnectionString = connectionString })
        )
            .ExistsAsync("key", createdAt, cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(exists).IsTrue();
    }

    [Test]
    public async Task ReadmeMigrationScript_ConvertsRowsOfEarlierVersions(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connectionString = NewDatabase();
        await using var keepAlive = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        var createdAt = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero).AddTicks(1_230_000);
        var id = Guid.NewGuid();

        // Shape of earlier versions: INTEGER ticks and uppercase identifiers.
        Execute(
            keepAlive,
            $$"""
            CREATE TABLE "OutboxMessage" ("Id" TEXT PRIMARY KEY, "EventType" TEXT, "Payload" TEXT, "CorrelationId" TEXT,
                "CausationId" TEXT, "CreatedAt" INTEGER, "UpdatedAt" INTEGER, "ProcessedAt" INTEGER,
                "NextRetryAt" INTEGER, "RetryCount" INTEGER DEFAULT 0, "Error" TEXT, "Status" INTEGER);
            CREATE TABLE "CommandDeadLetter" ("Id" TEXT, "OccurredAt" INTEGER);
            CREATE TABLE "AuditEntry" ("Id" TEXT, "OccurredAt" INTEGER);
            CREATE TABLE "IdempotencyKey" ("IdempotencyKey" TEXT, "CreatedAt" INTEGER);
            INSERT INTO "OutboxMessage" ("Id", "EventType", "Payload", "CreatedAt", "UpdatedAt", "Status")
                VALUES ('{{id.ToString().ToUpperInvariant()}}', '{{typeof(string).AssemblyQualifiedName}}', '{}',
                    {{createdAt.UtcTicks}}, {{createdAt.UtcTicks}}, 0);
            INSERT INTO "IdempotencyKey" VALUES ('key', {{createdAt.UtcTicks}});
            """
        );
        var readme = await File.ReadAllTextAsync(
                Path.Combine(AppContext.BaseDirectory, "EntityFramework.README.md"),
                cancellationToken
            )
            .ConfigureAwait(false);
        var section = readme.IndexOf("### Migrating SQLite data", StringComparison.Ordinal);
        var start = readme.IndexOf("```sql", section, StringComparison.Ordinal) + "```sql".Length;
        var script = readme[start..readme.IndexOf("```", start, StringComparison.Ordinal)];

        Execute(keepAlive, script);
        Execute(keepAlive, script);

        var pending = await CreateAdoRepository(connectionString)
            .GetPendingAsync(10, cancellationToken)
            .ConfigureAwait(false);
        await using var key = new SqliteCommand("SELECT \"CreatedAt\" FROM \"IdempotencyKey\"", keepAlive);

        _ = await Assert.That(pending.Single().Id).IsEqualTo(id);
        _ = await Assert.That(pending.Single().CreatedAt).IsEqualTo(createdAt);
        _ = await Assert
            .That((string?)await key.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))
            .IsEqualTo("2027-01-01T12:00:00.1230000+00:00");
    }

    private static string NewDatabase() => $"Data Source=interop_{Guid.NewGuid():N};Mode=Memory;Cache=Shared";

    private static async Task<SqliteConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql) =>
        SqliteException.ThrowExceptionForRC(raw.sqlite3_exec(connection.Handle, sql), connection.Handle);

    private static TestDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<TestDbContext>().UseSqlite(connectionString).Options);

    private static EntityFrameworkOutboxRepository<TestDbContext> CreateEntityFrameworkRepository(
        TestDbContext context
    ) => new(context, Options.Create(new OutboxOptions()), TimeProvider.System);

    private static SQLiteOutboxRepository CreateAdoRepository(string connectionString) =>
        new(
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

    private static OutboxMessage CreateMessage()
    {
        var createdAt = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventType = typeof(string),
            Payload = "{}",
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
            Status = OutboxMessageStatus.Pending,
        };
    }
}
