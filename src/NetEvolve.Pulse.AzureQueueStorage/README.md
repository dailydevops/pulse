# NetEvolve.Pulse.AzureQueueStorage

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.AzureQueueStorage.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.AzureQueueStorage/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.AzureQueueStorage.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.AzureQueueStorage/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Azure Queue Storage transport for the Pulse outbox pattern. A cost-effective alternative to Azure Service Bus, available in every Azure Storage account with a 48 KB raw message size limit.

## Features

- **Connection Flexibility**: Use a connection string or `DefaultAzureCredential` with a service URI.
- **Automatic Queue Creation**: Optionally creates the target queue on first use via `CreateQueueIfNotExists`.
- **Base64 Encoding**: Messages are JSON-serialized and Base64-encoded before sending, matching Azure Queue Storage requirements.
- **Size Guard**: Throws `InvalidOperationException` when a raw message exceeds 48 KB.
- **Sequential Batch Delivery**: `SendBatchAsync` iterates messages sequentially.
- **Dependency Injection**: Single call `UseAzureQueueStorageTransport` wires the transport.

## Installation

### .NET CLI

```bash
dotnet add package NetEvolve.Pulse.AzureQueueStorage
```

### PackageReference

```xml
<PackageReference Include="NetEvolve.Pulse.AzureQueueStorage" Version="x.x.x" />
```

## Quick Start

### Connection String

```csharp
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse;

var services = new ServiceCollection();

services.AddPulse(config => config.UseAzureQueueStorageTransport(
    connectionString: builder.Configuration["Storage:ConnectionString"]!
));
```

### Managed Identity

```csharp
services.AddPulse(config => config.UseAzureQueueStorageTransport(
    queueServiceUri: new Uri("https://myaccount.queue.core.windows.net")
));
```

## Configuration

| Option | Description |
|---|---|
| `ConnectionString` | Azure Storage connection string. Required when `QueueServiceUri` is not set. |
| `QueueServiceUri` | Azure Queue Storage service URI used with managed identity (`DefaultAzureCredential`). Required when `ConnectionString` is not set. |
| `QueueName` | Name of the queue to send messages to. Defaults to `pulse-outbox`. |
| `MessageVisibilityTimeout` | Optional initial delay before a sent message becomes visible to consumers. `null` means zero, so messages are visible immediately. It is not a processing lock. Must be between `00:00:00` and `7.00:00:00`, and smaller than a finite `MessageTimeToLive`. Without `MessageTimeToLive`, the service default of 7 days applies, so it must be smaller than `7.00:00:00`. |
| `MessageTimeToLive` | Optional time-to-live of each sent message. `null` keeps the service default of 7 days. Must be between one second and `int.MaxValue` seconds (about 68 years), or `AzureQueueStorageTransportOptions.NeverExpires` (`-00:00:01`) / `Timeout.InfiniteTimeSpan` for messages that never expire. |
| `CreateQueueIfNotExists` | Automatically creates the queue on first use. Defaults to `true`. |

### Visibility Timeout and Time-to-Live

Both options map to the [Put Message](https://learn.microsoft.com/rest/api/storageservices/put-message) operation and are validated at startup.

- `MessageVisibilityTimeout` delays the first delivery: the message stays invisible for this duration after it was sent. Consumers set their own visibility timeout when they receive a message.
- Without `MessageTimeToLive`, the service deletes a message 7 days after it was sent, even though the outbox already marked it as delivered. Set a longer value, or `NeverExpires`, when consumers can be offline for longer.
- Azure Queue Storage uses whole seconds, so fractions of a second are truncated.

```csharp
services.AddPulse(config => config.UseAzureQueueStorageTransport(
    connectionString: builder.Configuration["Storage:ConnectionString"]!,
    options => options.MessageTimeToLive = AzureQueueStorageTransportOptions.NeverExpires
));
```

## Configuration via appsettings.json

`UseAzureQueueStorageTransport` binds the `Pulse:Transports:AzureQueueStorage` section from `IConfiguration` automatically. No additional registration is required. If no `IConfiguration` is registered, binding is skipped.

```json
{
  "Pulse": {
    "Transports": {
      "AzureQueueStorage": {
        "QueueName": "my-outbox",
        "CreateQueueIfNotExists": true
      }
    }
  }
}
```

Values are applied in this order, and later values win:

1. The `Pulse:Transports:AzureQueueStorage` configuration section.
2. The explicit `connectionString` or `queueServiceUri` argument.
3. The `configureOptions` action.

## Queues

`UseAzureQueueStorage` keeps the items of an `IQueueHandler<TItem>` queue on Azure Queue Storage. See [Broker Queues](https://github.com/dailydevops/pulse/blob/main/src/NetEvolve.Pulse/README.md#broker-queues) for the common behavior.

```csharp
services.AddSingleton(new QueueServiceClient(new Uri("https://myaccount.queue.core.windows.net"), new DefaultAzureCredential()));

// Producer
services.AddPulse(config => config.AddQueue<Mail>(o => o.UseAzureQueueStorage(b => b.QueueName = "mails")));

// Consumer
services.AddPulse(config => config.AddQueue<Mail, MailConsumer>(o => o.UseAzureQueueStorage(b =>
{
    b.QueueName = "mails";
    b.MaxDeliveryCount = 5; // Default: 10
})));
```

`QueueServiceClient` comes from the DI container. The `Pulse:Transports:AzureQueueStorage` options apply to the outbox transport only. If an Azurite version rejects the API version of the client, set an older one with `QueueClientOptions.ServiceVersion`.

### Queue Names and Provisioning

`QueueName` is required, because the default name, the full type name, is not valid on Azure Queue Storage. It has 3 to 51 lowercase letters, digits and single hyphens, and starts and ends with a letter or digit. An invalid name fails when the queue is registered; Pulse never rewrites it.

Pulse never creates queues. Create both of them before the application starts:

| Queue | Purpose |
| --- | --- |
| `{name}` | The items. |
| `{name}-dead-letter` | Failed and unreadable items, and items beyond the delivery limit. |

| Application | Least privileged role, assigned per queue |
| --- | --- |
| Producer | `Storage Queue Data Message Sender` on `{name}` |
| Consumer | `Storage Queue Data Message Processor` on `{name}`, `Storage Queue Data Message Sender` on `{name}-dead-letter` |

At startup, Pulse peeks both queues and fails if one is missing. An application that may not read messages, such as a producer, skips the check, so a missing queue fails on the first operation.

### Behavior

- Delivery is at least once and the order is best effort. `StrictOrder` is not supported.
- A consumer receives one item at a time and keeps it invisible while it works on it. After a crash, the item becomes visible again within 30 seconds.
- An empty queue is polled with a pause that grows from 100 milliseconds to one second. Every poll is a billed storage transaction.
- An item is delivered at most `MaxDeliveryCount` times, 10 by default. When it comes back once more, for example because it keeps crashing the process, it moves to `{name}-dead-letter` with a warning in the log. The consumer and `OnFailed` are not called.
- Every delivery counts against `MaxDeliveryCount`, including an item that is returned on shutdown. An item that is in progress during that many shutdowns or crashes is dead-lettered without having failed.
- Delayed items are messages with an initial visibility timeout, at most 7 days.
- Items never expire.
- Items are serialized with `IPayloadSerializer` and Base64-encoded, so keep a serialized item within 48 KB. Keep the `MessageEncoding` of the client the same in all applications of a queue.

## Wire Format

Each outbox message is sent as a Base64-encoded UTF-8 JSON envelope:

```json
{
  "id": "0f8fad5b-d9cb-469f-a165-70867728950e",
  "eventType": "MyApp.Events.OrderCreated, MyApp",
  "payload": "{\"orderId\":42}",
  "correlationId": "corr-123",
  "causationId": null,
  "createdAt": "2026-09-24T10:15:00+00:00"
}
```

| Property | Description |
|---|---|
| `id` | Outbox message identifier. |
| `eventType` | Outbox event type identifier of the event. |
| `payload` | The event as written to the outbox by `IPayloadSerializer` when it was stored, embedded as a JSON string and not serialized again. |
| `correlationId` | Optional correlation identifier, written as `null` when absent. |
| `causationId` | Optional causation identifier, written as `null` when absent. |
| `createdAt` | Creation timestamp of the outbox message. |

The envelope is serialized with the `JsonSerializerOptions` configured through `services.Configure<JsonSerializerOptions>(...)`, the same options the default `IPayloadSerializer` uses, so converters and the encoder apply, for example to `createdAt`. Without a configured `Encoder`, `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` is used: the envelope is Base64-encoded into a queue and never embedded in HTML, and the default encoder would write every quote of the payload as `\u0022` and waste most of the size limit. The property names are fixed and the optional identifiers are always written, and `DefaultIgnoreCondition`, `ReferenceHandler` and `WriteIndented` are reset for the envelope, so neither these settings nor a naming policy change its shape or size. An internal source-generated context is appended to a copy of the options as fallback resolver, so the envelope needs no reflection in trimmed or NativeAOT applications.

## Requirements

- .NET 10.0 or .NET 11.0
- An Azure Storage account, or the Azurite emulator
- `Azure.Storage.Queues` and `Azure.Identity` (installed as dependencies)

## Related Packages

- [**NetEvolve.Pulse**](https://www.nuget.org/packages/NetEvolve.Pulse/) - Core mediator and outbox abstractions
- [**NetEvolve.Pulse.Extensibility**](https://www.nuget.org/packages/NetEvolve.Pulse.Extensibility/) - Core contracts and abstractions
- [**NetEvolve.Pulse.EntityFramework**](https://www.nuget.org/packages/NetEvolve.Pulse.EntityFramework/) - Entity Framework Core persistence for the outbox pattern
- [**NetEvolve.Pulse.SqlServer**](https://www.nuget.org/packages/NetEvolve.Pulse.SqlServer/) - SQL Server ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.PostgreSql**](https://www.nuget.org/packages/NetEvolve.Pulse.PostgreSql/) - PostgreSQL ADO.NET persistence for the outbox pattern
- [**NetEvolve.Pulse.AzureServiceBus**](https://www.nuget.org/packages/NetEvolve.Pulse.AzureServiceBus/) - Azure Service Bus transport for the outbox pattern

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
