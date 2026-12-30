# NetEvolve.Pulse.AzureServiceBus

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.AzureServiceBus.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.AzureServiceBus/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.AzureServiceBus.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.AzureServiceBus/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Native Azure Service Bus transport for Pulse outbox delivery with dynamic topic routing, batching, managed identity, and built-in health checks.

## Features

- **Dynamic Topic Routing**: Route outbox events to different queues or topics using `ITopicNameResolver` based on message content or metadata.
- **Connection Flexibility**: Use a connection string or `DefaultAzureCredential` with a fully qualified namespace.
- **Batching**: Toggle batch sending per outbox batch to reduce broker calls. Messages are automatically grouped by resolved topic name for efficient batching.
- **Health Checks**: Reports transport availability by checking the Service Bus client's local closed/open state (does not verify network connectivity to Azure Service Bus).
- **Queues**: Keeps the items of `IQueueHandler<TItem>` queues on Service Bus, see [Queues](#queues).
- **Dependency Injection**: Single call `UseAzureServiceBusTransport` wires the Service Bus client and transport.
- **Env/Emulator Friendly**: Works with Azure-hosted namespaces, dev tunnels, or local emulator connection strings.

## Installation

### .NET CLI

```bash
dotnet add package NetEvolve.Pulse.AzureServiceBus
```

### PackageReference

```xml
<PackageReference Include="NetEvolve.Pulse.AzureServiceBus" Version="x.x.x" />
```

## Quick Start

```csharp
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse;

var services = new ServiceCollection();

services.AddPulse(config => config.UseAzureServiceBusTransport(options =>
{
    options.ConnectionString = builder.Configuration["ServiceBus:ConnectionString"];
    options.EnableBatching = true;
}));
```

### Managed Identity Example

```csharp
services.AddPulse(config => config.UseAzureServiceBusTransport(options =>
{
    options.FullyQualifiedNamespace = "contoso.servicebus.windows.net";
}));
```

## Topic Name Resolution

The transport uses `ITopicNameResolver` to determine the destination queue or topic name for each outbox message. By default, the `DefaultTopicNameResolver` returns the `Type.Name` of `OutboxMessage.EventType`, which is a `System.Type` (e.g., an event of type `MyApp.Events.OrderCreated` resolves to `"OrderCreated"`).

You can provide a custom resolver to implement different routing strategies:

```csharp
public class CustomTopicNameResolver : ITopicNameResolver
{
    public string Resolve(OutboxMessage message)
    {
        // Route based on event type, metadata, or other logic
        return message.EventType.Name.Contains("Order", StringComparison.Ordinal) ? "orders-topic" : "events-topic";
    }
}

// Register the custom resolver
services.AddSingleton<ITopicNameResolver, CustomTopicNameResolver>();
```

## Configuration

| Option | Description |
|---|---|
| `ConnectionString` | Connection string for the Service Bus namespace. Required when `FullyQualifiedNamespace` is not set. |
| `FullyQualifiedNamespace` | FQDN (e.g., `contoso.servicebus.windows.net`) used with managed identity (`DefaultAzureCredential`). |
| `EnableBatching` | Enables batch sending per outbox batch. Messages are grouped by resolved topic name for efficient batching. Defaults to `true`. See "Partitioned Entities with Duplicate Detection" below. |

### Partitioned Entities with Duplicate Detection

If a queue or topic is partitioned and has duplicate detection enabled, Service Bus uses the `MessageId` as the partition key. In a partitioned Premium namespace every entity is partitioned, but duplicate detection is still set per entity. Each outbox message has its own `MessageId`, and the service rejects a batch whose messages have different partition keys ([Microsoft Learn](https://learn.microsoft.com/azure/service-bus-messaging/service-bus-partitioning#use-of-partition-keys)).

When the service rejects a batch for this reason, the transport sends the messages of that batch one at a time. Every later message for that entity is also sent individually, for as long as the transport lives. No message is lost, and each message keeps its own `MessageId`. This costs one rejected request per entity. To avoid it, set `EnableBatching = false` for namespaces with such entities:

```csharp
services.AddPulse(config => config.UseAzureServiceBusTransport(options =>
{
    options.FullyQualifiedNamespace = "contoso.servicebus.windows.net";
    options.EnableBatching = false;
}));
```

## Queues

`UseAzureServiceBus` keeps the items of a queue on Service Bus. Register a `ServiceBusClient`:

```csharp
services.AddSingleton(new ServiceBusClient("contoso.servicebus.windows.net", new DefaultAzureCredential()));

// Producer
services.AddPulse(config => config.AddQueue<Mail>(o => o.UseAzureServiceBus(b => b.QueueName = "mails")));

// Consumer
services.AddPulse(config => config.AddQueue<Mail, MailConsumer>(o => o.UseAzureServiceBus(b => b.QueueName = "mails")));
```

The queue name defaults to the full type name of the item. Service Bus does not allow every character of a type name, for example the `+` of a nested type, so set `QueueName` in that case.

### Provisioning

Pulse never creates, changes or reads the definition of a queue. Producers only need the `Azure Service Bus Data Sender` role, consumers the `Azure Service Bus Data Receiver` role. Create the queue with your infrastructure code before the application starts:

| Queue setting | Value |
| --- | --- |
| Requires session | Enabled if, and only if, `StrictOrder` is set. It cannot be changed later and needs the Standard or Premium tier. |
| Max delivery count | At least 10 (the default). See below. |
| Lock duration | Any. Pulse renews the locks until an item is settled. A longer duration needs fewer renewals, a shorter one returns the items of a crashed consumer sooner. |
| Dead-lettering on message expiration | Enable it, or set the time to live so that no item expires. Otherwise an expired item is deleted. |
| Duplicate detection, partitioning | Not required. |

Failed and unreadable items move to the dead-letter subqueue, which every Service Bus queue has.

Every delivery counts against the max delivery count, including an item that a consumer returns on shutdown. An item that is in progress during that many shutdowns or crashes moves to the dead-letter subqueue without having failed.

### What Is Verified When

| Problem | Application with the Listen claim | Application with the Send claim only |
| --- | --- | --- |
| Queue does not exist | at startup | first `EnqueueAsync` |
| Queue requires sessions, `StrictOrder` is not set | at startup | first `EnqueueAsync` |
| `StrictOrder` is set, queue has no sessions | at startup | not detected, only the consumer reports it |

### Behavior

- With `StrictOrder`, all items share one session. One instance holds it and the others stand by.
- Nothing is prefetched, so only the item that is being consumed is locked.
- Delayed items are [scheduled messages](https://learn.microsoft.com/azure/service-bus-messaging/message-sequencing#scheduled-messages).
- Delivery is at least once. A consumer must tolerate an item that it sees again.

## Health Checks

`AzureServiceBusMessageTransport.IsHealthyAsync` checks if the Service Bus client is operational by verifying the client is not closed. This only inspects the local state of the client and does **not** verify actual network connectivity to Azure Service Bus. Operators should be aware that a healthy state here does not guarantee remote connectivity.

## Requirements

- .NET 8.0, .NET 9.0, or .NET 10.0
- An Azure Service Bus namespace, or a local emulator connection string
- `Azure.Messaging.ServiceBus` and `Azure.Identity` (installed as dependencies)

## Related Packages

- [**NetEvolve.Pulse**](https://www.nuget.org/packages/NetEvolve.Pulse/) - Core mediator and outbox abstractions
- [**NetEvolve.Pulse.Extensibility**](https://www.nuget.org/packages/NetEvolve.Pulse.Extensibility/) - Core contracts and abstractions
- [**NetEvolve.Pulse.EntityFramework**](https://www.nuget.org/packages/NetEvolve.Pulse.EntityFramework/) - Entity Framework Core persistence for the outbox pattern
- [**NetEvolve.Pulse.SqlServer**](https://www.nuget.org/packages/NetEvolve.Pulse.SqlServer/) - SQL Server ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.PostgreSql**](https://www.nuget.org/packages/NetEvolve.Pulse.PostgreSql/) - PostgreSQL ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.Dapr**](https://www.nuget.org/packages/NetEvolve.Pulse.Dapr/) - Dapr pub/sub transport for the outbox pattern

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
