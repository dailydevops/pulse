# NetEvolve.Pulse.Redis

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.Redis.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Redis/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.Redis.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Redis/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Redis integrations for Pulse using `StackExchange.Redis`: an idempotency store and a Redis Streams outbox transport.

The idempotency store implements `IIdempotencyKeyRepository` with atomic single round-trip operations for high-throughput, distributed idempotency enforcement: `SET NX` when no `TimeToLive` is set, and a server-side Lua script that also refreshes expired keys when a `TimeToLive` is set.

## Features

- Redis Streams outbox transport (`UseRedisStreamsTransport`) that publishes outbox messages with `XADD` and creates the consumer group on demand
- Without a `TimeToLive`: atomic `SET key value NX` in a single round-trip
- With a `TimeToLive`: one atomic Lua script (`EVAL`) that reserves an absent key, or refreshes an expired key and resets its `PX` expiry
- Keys namespaced as `{Schema}:{TableName}:{idempotencyKey}` (default `pulse:IdempotencyKey:{idempotencyKey}`)
- Logical TTL evaluated through `TimeProvider`, plus a physical Redis expiry for automatic cleanup
- Startup validation via `ValidateOnStart()`
- Requires `IConnectionMultiplexer` registered by the caller; the multiplexer's default database is used

## Installation

### NuGet Package Manager

```powershell
Install-Package NetEvolve.Pulse.Redis
```

### .NET CLI

```bash
dotnet add package NetEvolve.Pulse.Redis
```

### PackageReference

```xml
<PackageReference Include="NetEvolve.Pulse.Redis" />
```

## Quick Start

```csharp
// 1. Register IConnectionMultiplexer (StackExchange.Redis)
services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect("localhost:6379"));

// 2. Register the Redis idempotency store
services.AddPulse(config => config
    .AddRedisIdempotencyStore()
);
```

## Configuration

Configure the shared `IdempotencyKeyOptions` via code:

```csharp
services.AddPulse(config => config
    .AddRedisIdempotencyStore(opts =>
    {
        opts.Schema = "myapp";
        opts.TableName = "idempotency";
        opts.TimeToLive = TimeSpan.FromHours(48);
    })
);
```

No configuration section is bound automatically. To use `appsettings.json`, bind the options yourself, for example
`services.Configure<IdempotencyKeyOptions>(configuration.GetSection("MySection"))`.

## Options

| Property | Default | Description |
|---|---|---|
| `Schema` | `"pulse"` | First segment of the Redis key. `null` or empty yields an empty segment (`:IdempotencyKey:{key}`). |
| `TableName` | `"IdempotencyKey"` | Second segment of the Redis key. Must not be `null`, empty, or whitespace. |
| `TimeToLive` | `null` | Logical expiry. When `null`, keys never expire logically. When set, it must be greater than zero and at most `TimeSpan.MaxValue` minus one hour (the physical expiry adds one hour). |

The physical Redis expiry of each key is `TimeToLive` plus one hour. When `TimeToLive` is `null`, keys are stored without a Redis expiry. They are only removed if the server's `maxmemory-policy` evicts non-volatile keys (`allkeys-*`), and doing so breaks duplicate detection. Under `volatile-*` or `noeviction` policies the key space grows until the server runs out of memory. Set a `TimeToLive` if the key space must stay bounded.

When `TimeToLive` is set, reservation runs a Lua script. The Redis user must be allowed to run scripting commands (`EVAL` and `EVALSHA`, for example through the ACL category `+@scripting`). Managed tiers or ACLs that block scripting make reservation fail once a `TimeToLive` is configured.

The script compares stored timestamps as UTC round-trip text. The provider always writes UTC values. A value with a non-UTC offset, written by an earlier version through a direct `IIdempotencyKeyRepository.StoreAsync` call, is treated as present until its physical Redis expiry removes it. A value stored while `TimeToLive` was `null` has no physical expiry, so delete such keys manually if they must become reservable again.
Invalid options cause an `OptionsValidationException` at startup or on first resolution of the options.

Idempotency keys can be up to 450 characters long and are compared case-sensitively. See [Idempotency Keys](https://github.com/dailydevops/pulse/blob/main/src/NetEvolve.Pulse/README.md#idempotency-keys) in the `NetEvolve.Pulse` README.

## Redis Streams Transport

`UseRedisStreamsTransport` configures the outbox to publish messages to a Redis stream. The transport only publishes (`XADD`); it does not read from the stream. When `CreateStreamIfNotExists` is enabled, it creates the consumer group lazily on the first send.

`IConnectionMultiplexer` must be registered by the caller. The transport replaces any previously registered `IMessageTransport`.

```csharp
// Register IConnectionMultiplexer first
services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect("localhost:6379"));

// Default options
services.AddPulse(config => config
    .UseRedisStreamsTransport()
);

// Or with custom options
services.AddPulse(config => config
    .UseRedisStreamsTransport(opts =>
    {
        opts.StreamKey = "my-app:outbox";
        opts.ConsumerGroupName = "my-app-processor";
    })
);
```

### Streams Options

| Property | Default | Description |
|---|---|---|
| `StreamKey` | `"pulse:outbox"` | Key of the Redis stream that outbox messages are added to. Must not be `null`, empty, or whitespace. |
| `ConsumerGroupName` | `"pulse-processor"` | Name of the consumer group created on the stream. Must not be `null`, empty, or whitespace. |
| `ConsumerName` | `Environment.MachineName` | Name of the consumer within the consumer group. Currently unused: the transport only publishes. Reserved for consumer-side reading. |
| `Database` | `-1` | Redis database index. `-1` selects the multiplexer's default database. |
| `CreateStreamIfNotExists` | `true` | Creates the consumer group (and the stream, if absent) when it does not exist. |

Invalid options cause an `OptionsValidationException` at startup.

### Streams Configuration via appsettings.json

The options are also bound automatically from the `Pulse:Transports:RedisStreams` section. Values set in code through the `configure` action override values from configuration.

```json
{
  "Pulse": {
    "Transports": {
      "RedisStreams": {
        "StreamKey": "my-app:outbox",
        "ConsumerGroupName": "my-app-processor",
        "Database": 1,
        "CreateStreamIfNotExists": true
      }
    }
  }
}
```

## Requirements

- .NET 8.0, .NET 9.0, or .NET 10.0
- A Redis server and `StackExchange.Redis` (`IConnectionMultiplexer` registered by the caller)

## Related Packages

- [**NetEvolve.Pulse**](https://www.nuget.org/packages/NetEvolve.Pulse/) - Core mediator and outbox abstractions
- [**NetEvolve.Pulse.Extensibility**](https://www.nuget.org/packages/NetEvolve.Pulse.Extensibility/) - Core contracts and abstractions
- [**NetEvolve.Pulse.EntityFramework**](https://www.nuget.org/packages/NetEvolve.Pulse.EntityFramework/) - Entity Framework Core persistence for the outbox pattern
- [**NetEvolve.Pulse.SqlServer**](https://www.nuget.org/packages/NetEvolve.Pulse.SqlServer/) - SQL Server ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.PostgreSql**](https://www.nuget.org/packages/NetEvolve.Pulse.PostgreSql/) - PostgreSQL ADO.NET persistence for the outbox pattern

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
