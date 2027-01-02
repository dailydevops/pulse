# NetEvolve.Pulse.Kafka

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.Kafka.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Kafka/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.Kafka.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Kafka/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Apache Kafka transport for the [NetEvolve.Pulse](https://github.com/dailydevops/pulse) outbox processor.

Delivers outbox messages directly to Kafka topics using the [Confluent.Kafka](https://github.com/confluentinc/confluent-kafka-dotnet) producer.

## Features

- **Direct delivery**: Publishes outbox messages to Kafka topics through the Confluent.Kafka producer, individually or in batches
- **Topic routing**: Resolves the topic of each message through a replaceable `ITopicNameResolver`
- **Topic auto-creation**: Creates missing topics through the Kafka admin client, configurable via `KafkaTransportOptions`
- **Health checks**: `IsHealthyAsync` queries cluster metadata to report broker availability

## Installation

### NuGet Package Manager

```powershell
Install-Package NetEvolve.Pulse.Kafka
```

### .NET CLI

```bash
dotnet add package NetEvolve.Pulse.Kafka
```

### PackageReference

```xml
<PackageReference Include="NetEvolve.Pulse.Kafka" />
```

## Getting Started

Register the Confluent.Kafka producer and admin client in DI, then call `UseKafkaTransport()`:

```csharp
// 1. Register the Confluent.Kafka producer (user's responsibility)
services.AddSingleton<IProducer<string, string>>(sp =>
    new ProducerBuilder<string, string>(
        new ProducerConfig { BootstrapServers = "localhost:9092", Acks = Acks.All })
    .Build());

// 2. Register the admin client (used for topic auto-creation and health checks)
services.AddSingleton<IAdminClient>(sp =>
    new AdminClientBuilder(
        new AdminClientConfig { BootstrapServers = "localhost:9092" })
    .Build());

// 3. Register the Pulse Kafka transport
services.AddPulse(config => config.AddOutbox().UseKafkaTransport());
```

## Topic Routing

Topic names are resolved by the registered `ITopicNameResolver`. The default implementation
(registered by `AddOutbox()`) returns the `Type.Name` of `OutboxMessage.EventType`, which is a `System.Type`,
e.g. an event of type `MyApp.Events.OrderCreated` resolves to `"OrderCreated"`.

Register a custom `ITopicNameResolver` **before** calling `UseKafkaTransport()` to override:

```csharp
services.AddSingleton<ITopicNameResolver, MyCustomTopicNameResolver>();
services.AddPulse(config => config.AddOutbox().UseKafkaTransport());
```

## Topic Auto-Creation

`AutoCreateTopics` is `true` by default. Before the first message to a topic, the transport calls
`IAdminClient.CreateTopicsAsync` with these `KafkaTransportOptions`. It caches the topic once creation succeeds,
reports `TOPIC_ALREADY_EXISTS` or is rejected with an authorization error. Any other failure is retried on the next
send (once per topic within a batch):

| Option | Default | Description |
|---|---|---|
| `AutoCreateTopics` | `true` | Create each topic before its first message. |
| `DefaultPartitionCount` | `1` | Partition count of auto-created topics. |
| `DefaultReplicationFactor` | `1` | Replication factor of auto-created topics. Most production clusters need `3`. |
| `MessageRetention` | `null` | `retention.ms` of auto-created topics; `null` uses the broker default. |

Creating a topic needs the `CREATE` ACL on the cluster or on the topic. When the broker answers with
`TOPIC_AUTHORIZATION_FAILED` or `CLUSTER_AUTHORIZATION_FAILED`, the transport stops trying to create that topic
and produces to it anyway. If the topic cannot be described either, it logs a warning. Any other creation error
(for example `POLICY_VIOLATION` or `INVALID_REPLICATION_FACTOR`) fails the send with an
`InvalidOperationException` that names the topic.

On managed clusters with pre-provisioned topics, turn auto-creation off:

```csharp
services.AddPulse(config => config.AddOutbox().UseKafkaTransport(options => options.AutoCreateTopics = false));
```

## Configuration

The options are also bound from the `Pulse:Transports:Kafka` configuration section. Values set in code through the `configureOptions` action override values from configuration.

```json
{
  "Pulse": {
    "Transports": {
      "Kafka": {
        "DefaultPartitionCount": 6,
        "DefaultReplicationFactor": 3,
        "MessageRetention": "7.00:00:00"
      }
    }
  }
}
```

With `AutoCreateTopics`, the host fails at startup if `DefaultPartitionCount` or `DefaultReplicationFactor` is neither positive nor `-1` (broker default), or if `MessageRetention` is negative other than `-1` millisecond (keep forever).

## Notes

- `IProducer<string, string>` and `IAdminClient` must be registered by the caller.
- `IsHealthyAsync` queries cluster metadata; returns `false` when the broker is unreachable.

## Requirements

- .NET 10.0 or .NET 11.0
- An Apache Kafka cluster reachable from the application
- `IProducer<string, string>` and `IAdminClient` from `Confluent.Kafka`, registered by the caller

## Related Packages

- [**NetEvolve.Pulse**](https://www.nuget.org/packages/NetEvolve.Pulse/) - Core mediator and outbox abstractions
- [**NetEvolve.Pulse.Extensibility**](https://www.nuget.org/packages/NetEvolve.Pulse.Extensibility/) - Core contracts and abstractions
- [**NetEvolve.Pulse.EntityFramework**](https://www.nuget.org/packages/NetEvolve.Pulse.EntityFramework/) - Entity Framework Core persistence for the outbox pattern
- [**NetEvolve.Pulse.SqlServer**](https://www.nuget.org/packages/NetEvolve.Pulse.SqlServer/) - SQL Server ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.PostgreSql**](https://www.nuget.org/packages/NetEvolve.Pulse.PostgreSql/) - PostgreSQL ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.RabbitMQ**](https://www.nuget.org/packages/NetEvolve.Pulse.RabbitMQ/) - RabbitMQ transport for the outbox pattern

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
