# NetEvolve.Pulse.MySql

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.MySql.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.MySql/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.MySql.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.MySql/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

MySQL persistence provider for the [Pulse](https://github.com/dailydevops/pulse) outbox and idempotency patterns using plain ADO.NET.

## Features

- **Outbox pattern**: `MySqlOutboxRepository` with `SELECT … FOR UPDATE SKIP LOCKED` for safe concurrent polling
- **Dead-letter management**: `MySqlOutboxManagement` for inspection, replay, and statistics via `IOutboxManagement`
- **Idempotency store**: `MySqlIdempotencyKeyRepository` for at-most-once command processing
- **Plain ADO.NET**: No ORM overhead, direct MySQL access via `MySql.Data`
- **Schema interchangeability**: Encoding compatible with the `NetEvolve.Pulse.EntityFramework` MySQL provider

## Installation

### NuGet Package Manager

```powershell
Install-Package NetEvolve.Pulse.MySql
```

### .NET CLI

```bash
dotnet add package NetEvolve.Pulse.MySql
```

### PackageReference

```xml
<PackageReference Include="NetEvolve.Pulse.MySql" />
```

## Overview

`NetEvolve.Pulse.MySql` provides MySQL-backed implementations of the outbox and idempotency patterns:

- **`MySqlOutboxRepository`** — Implements `IOutboxRepository` with optimized MySQL queries and schema scripts for table creation.
- **`MySqlOutboxManagement`** — Implements `IOutboxManagement` for dead-letter inspection, replay, and statistics.
- **`MySqlIdempotencyKeyRepository`** — Implements `IIdempotencyKeyRepository` for at-most-once command processing.


## Getting Started

### 1. Create the database schema

Run the SQL scripts from the `Scripts/` folder against your MySQL database:

```bash
mysql -u <user> -p <database> < OutboxMessage.sql
mysql -u <user> -p <database> < IdempotencyKey.sql
```

### Upgrading an existing schema

The scripts are safe to re-run. Every index is guarded by an `information_schema.statistics` check, because MySQL 8.0 has no `CREATE INDEX IF NOT EXISTS`. Re-running a script after upgrading the package is the supported way to apply indexes added in later releases. Existing tables and indexes are left unchanged.

For example, deployments created before `IX_OutboxMessage_Status_UpdatedAt` existed can re-run `OutboxMessage.sql`. They can also apply the index on its own:

```sql
SET @pulse_sql := IF(
    (SELECT COUNT(*) FROM information_schema.statistics
        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'OutboxMessage' AND INDEX_NAME = 'IX_OutboxMessage_Status_UpdatedAt') = 0,
    'CREATE INDEX `IX_OutboxMessage_Status_UpdatedAt` ON `OutboxMessage` (`Status`, `UpdatedAt`)',
    'DO 0'
);
PREPARE pulse_stmt FROM @pulse_sql;
EXECUTE pulse_stmt;
DEALLOCATE PREPARE pulse_stmt;
```

The scripts use a session user variable (`@pulse_sql`). To execute them through MySql.Data instead of the `mysql` client, set `AllowUserVariables=True` in the connection string.

### Idempotency key length and case sensitivity

- Keys can be up to 450 characters long (`IdempotencyKeySchema.MaxLengths.IdempotencyKey`). `ExistsAsync`, `StoreAsync` and `TryReserveAsync` reject a longer key with an `ArgumentOutOfRangeException`. Keys are never truncated. The column stays `VARCHAR(500)`, so existing rows need no change.
- The key column uses the binary collation `utf8mb4_bin`, so keys are case-sensitive and accent-sensitive: `aBc123` and `ABC123` are two different keys. `utf8mb4_bin` is a `PAD SPACE` collation, so trailing spaces are not significant.
- Keys are stored with a plain `INSERT`, and a duplicate key (`ER_DUP_ENTRY`, 1062) counts as an existing key. `INSERT IGNORE` is no longer used, because it turned data errors into warnings.

Tables created by earlier releases use `utf8mb4_unicode_ci`. Re-running `IdempotencyKey.sql` switches the key column to `utf8mb4_bin`. To apply the change on its own:

```sql
ALTER TABLE `IdempotencyKey`
    MODIFY `IdempotencyKey` VARCHAR(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL;
```

### 2. Register services

**Outbox:**

```csharp
services.AddPulse(config => config
    .AddOutbox()
    .AddMySqlOutbox("Server=localhost;Database=mydb;User Id=root;Password=secret;")
);
```

**Idempotency:**

```csharp
services.AddPulse(config => config
    .AddMySqlIdempotencyStore("Server=localhost;Database=mydb;User Id=root;Password=secret;")
);
```

## Data Types

| C# type | MySQL column type | Encoding |
|---|---|---|
| `Guid` | `BINARY(16)` | `Guid.ToByteArray()` / `new Guid(byte[])` |
| `DateTimeOffset` | `BIGINT` | UTC ticks |

This encoding is interchangeable with the `NetEvolve.Pulse.EntityFramework` MySQL provider.

## Notes

MySQL does not use schema namespaces in the same way as SQL Server or PostgreSQL. The `OutboxOptions.Schema` and `IdempotencyKeyOptions.Schema` properties are **not used**; tables are always created in the active database specified by the connection string.

## Requirements

- .NET 8.0, .NET 9.0, or .NET 10.0
- **MySQL 8.0 or later** — Required for `SELECT … FOR UPDATE SKIP LOCKED` support (concurrent polling safety)
- **`MySql.Data`** — Oracle MySQL Connector/NET

## Related Packages

- [**NetEvolve.Pulse**](https://www.nuget.org/packages/NetEvolve.Pulse/) - Core mediator and outbox abstractions
- [**NetEvolve.Pulse.Extensibility**](https://www.nuget.org/packages/NetEvolve.Pulse.Extensibility/) - Core contracts and abstractions
- [**NetEvolve.Pulse.EntityFramework**](https://www.nuget.org/packages/NetEvolve.Pulse.EntityFramework/) - Entity Framework Core persistence for the outbox pattern
- [**NetEvolve.Pulse.SqlServer**](https://www.nuget.org/packages/NetEvolve.Pulse.SqlServer/) - SQL Server ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.PostgreSql**](https://www.nuget.org/packages/NetEvolve.Pulse.PostgreSql/) - PostgreSQL ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.SQLite**](https://www.nuget.org/packages/NetEvolve.Pulse.SQLite/) - SQLite embedded persistence for the outbox pattern

## Documentation

For complete documentation, please visit the [official documentation](https://github.com/dailydevops/pulse/blob/main/README.md).

## Contributing

Contributions are welcome! Please read the [Contributing Guidelines](https://github.com/dailydevops/pulse/blob/main/CONTRIBUTING.md) before submitting a pull request.

## Support

- **Issues**: Report bugs or request features on [GitHub Issues](https://github.com/dailydevops/pulse/issues)
- **Documentation**: Read the full documentation at [https://github.com/dailydevops/pulse](https://github.com/dailydevops/pulse)

## License

This project is licensed under the MIT License - see the [LICENSE](https://github.com/dailydevops/pulse/blob/main/LICENSE) file for details.

---

> [!NOTE]
> **Made with ❤️ by the NetEvolve Team**
> Visit us at [https://daily-devops.net](https://daily-devops.net) for more information about our services and solutions.
