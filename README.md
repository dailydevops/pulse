# NetEvolve Pulse

[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](LICENSE)
[![Build Status](https://img.shields.io/github/actions/workflow/status/dailydevops/pulse/cicd.yml?branch=main)](https://github.com/dailydevops/pulse/actions)
[![Contributors](https://img.shields.io/github/contributors/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/graphs/contributors)
[![Mutation testing badge](https://img.shields.io/endpoint?style=flat&url=https%3A%2F%2Fbadge-api.stryker-mutator.io%2Fgithub.com%2Fdailydevops%2Fpulse%2Fmain)](https://dashboard.stryker-mutator.io/reports/github.com/dailydevops/pulse/main)

## Overview

NetEvolve Pulse delivers a high-performance CQRS mediator with an interceptor-enabled pipeline for commands, queries, and events. It targets .NET services that need predictable dispatching, strong typing, and first-class observability. The solution is designed for APIs, background workers, and modular libraries that require clean message handling with minimal ceremony.

## Projects

### Core Libraries

- **NetEvolve.Pulse** — Mediator implementation with interceptor pipeline, outbox pattern support, and DI integration ([src/NetEvolve.Pulse/README.md](src/NetEvolve.Pulse/README.md))
- **NetEvolve.Pulse.Extensibility** — Contracts and abstractions for commands, queries, events, handlers, and configurators ([src/NetEvolve.Pulse.Extensibility/README.md](src/NetEvolve.Pulse.Extensibility/README.md))
- **NetEvolve.Pulse.Sagas** — Saga / process manager: event-driven multi-step workflows with typed, persisted state ([src/NetEvolve.Pulse.Sagas/README.md](src/NetEvolve.Pulse.Sagas/README.md))
- **NetEvolve.Pulse.Sagas.EntityFramework** — Entity Framework Core saga state repository ([src/NetEvolve.Pulse.Sagas.EntityFramework/README.md](src/NetEvolve.Pulse.Sagas.EntityFramework/README.md))

### Tooling

- **NetEvolve.Pulse.SourceGeneration** — Roslyn incremental source generator that automatically emits DI registration code for handler classes annotated with `[PulseHandler]` or `[PulseHandler<TMessage>]`; closes open-generic handlers for specific message types at compile time; detects missing, duplicate, and incompatible registrations via PULSE001–PULSE007 diagnostics ([src/NetEvolve.Pulse.SourceGeneration/README.md](src/NetEvolve.Pulse.SourceGeneration/README.md))

### Integration Libraries

- **NetEvolve.Pulse.AspNetCore** — ASP.NET Core Minimal API integration: `IEndpointRouteBuilder` extension methods that map mediator commands, queries, and stream queries directly to HTTP endpoints (`MapCommand`, `MapQuery`, `MapStreamQuery`) using the `CommandHttpMethod` enum (`Post`, `Put`, `Patch`, `Delete`), SignalR stream query hubs via `MapStreamQueryHub`, and inspector endpoints for the outbox, audit trail, and command dead letters (`MapOutboxInspector`, `MapAuditInspector`, `MapCommandDeadLetterInspector`) ([src/NetEvolve.Pulse.AspNetCore/README.md](src/NetEvolve.Pulse.AspNetCore/README.md))
- **NetEvolve.Pulse.AspNetCore.Grpc** — ASP.NET Core gRPC integration: `PulseGrpcStreamService<TQuery, TResponse>` exposes streaming queries as server-streaming RPCs with client cancellation, registered via `MapStreamQueryGrpc<TService>()` ([src/NetEvolve.Pulse.AspNetCore.Grpc/README.md](src/NetEvolve.Pulse.AspNetCore.Grpc/README.md))
- **NetEvolve.Pulse.FluentValidation** — Automatic pre-handler validation via FluentValidation: resolves all `IValidator<TRequest>` instances and throws `ValidationException` on failure, with no impact when no validators are registered ([src/NetEvolve.Pulse.FluentValidation/README.md](src/NetEvolve.Pulse.FluentValidation/README.md))
- **NetEvolve.Pulse.HttpCorrelation** — Automatically propagates the HTTP correlation ID from `IHttpCorrelationAccessor` into every `IRequest<TResponse>` and `IEvent` dispatched through the mediator, without overwriting a caller-set value ([src/NetEvolve.Pulse.HttpCorrelation/README.md](src/NetEvolve.Pulse.HttpCorrelation/README.md))

### Provider Libraries

#### Persistence

- **NetEvolve.Pulse.EntityFramework** — Entity Framework Core persistence for the outbox pattern ([src/NetEvolve.Pulse.EntityFramework/README.md](src/NetEvolve.Pulse.EntityFramework/README.md))
- **NetEvolve.Pulse.SqlServer** — SQL Server ADO.NET persistence for the outbox pattern ([src/NetEvolve.Pulse.SqlServer/README.md](src/NetEvolve.Pulse.SqlServer/README.md))
- **NetEvolve.Pulse.PostgreSql** — PostgreSQL ADO.NET persistence for the outbox pattern using `Npgsql` with `FOR UPDATE SKIP LOCKED` for concurrent access ([src/NetEvolve.Pulse.PostgreSql/README.md](src/NetEvolve.Pulse.PostgreSql/README.md))
- **NetEvolve.Pulse.MySql** — MySQL ADO.NET persistence for the outbox pattern and the idempotency store using `SELECT … FOR UPDATE SKIP LOCKED` ([src/NetEvolve.Pulse.MySql/README.md](src/NetEvolve.Pulse.MySql/README.md))
- **NetEvolve.Pulse.SQLite** — SQLite embedded persistence for the outbox pattern, designed for edge and CLI scenarios ([src/NetEvolve.Pulse.SQLite/README.md](src/NetEvolve.Pulse.SQLite/README.md))
- **NetEvolve.Pulse.MongoDB** — MongoDB persistence for the outbox pattern using the official MongoDB C# driver ([src/NetEvolve.Pulse.MongoDB/README.md](src/NetEvolve.Pulse.MongoDB/README.md))
- **NetEvolve.Pulse.CosmosDb** — Azure Cosmos DB persistence for the outbox pattern with optimistic concurrency ([src/NetEvolve.Pulse.CosmosDb/README.md](src/NetEvolve.Pulse.CosmosDb/README.md))
- **NetEvolve.Pulse.Redis** — Redis idempotency store and Redis Streams outbox transport using `StackExchange.Redis` ([src/NetEvolve.Pulse.Redis/README.md](src/NetEvolve.Pulse.Redis/README.md))

#### Transport

- **NetEvolve.Pulse.AzureQueueStorage** — Azure Queue Storage transport for the outbox pattern with connection string and managed identity support, and broker queues ([src/NetEvolve.Pulse.AzureQueueStorage/README.md](src/NetEvolve.Pulse.AzureQueueStorage/README.md))
- **NetEvolve.Pulse.AzureServiceBus** — Azure Service Bus transport for the outbox pattern with dynamic topic routing and managed identity support, and broker queues ([src/NetEvolve.Pulse.AzureServiceBus/README.md](src/NetEvolve.Pulse.AzureServiceBus/README.md))
- **NetEvolve.Pulse.Dapr** — Dapr pub/sub transport for the outbox pattern, publishing messages to any Dapr-supported broker via `DaprClient` ([src/NetEvolve.Pulse.Dapr/README.md](src/NetEvolve.Pulse.Dapr/README.md))
- **NetEvolve.Pulse.Kafka** — Apache Kafka transport for the outbox pattern via the Confluent.Kafka producer ([src/NetEvolve.Pulse.Kafka/README.md](src/NetEvolve.Pulse.Kafka/README.md))
- **NetEvolve.Pulse.RabbitMQ** — RabbitMQ transport for the outbox pattern via the official .NET RabbitMQ client ([src/NetEvolve.Pulse.RabbitMQ/README.md](src/NetEvolve.Pulse.RabbitMQ/README.md))

#### Resilience

- **NetEvolve.Pulse.Polly** — Polly v8 resilience policies integration for retry, circuit breaker, and timeout strategies ([src/NetEvolve.Pulse.Polly/README.md](src/NetEvolve.Pulse.Polly/README.md))

### Samples

- **NetEvolve.Pulse.Xample.Aot** — NativeAOT smoke application that exercises commands, queries, stream queries, events, and the outbox type round-trip; published and run on every pull request by `.github/workflows/aot.yml` ([samples/NetEvolve.Pulse.Xample.Aot](samples/NetEvolve.Pulse.Xample.Aot))

### Tests

- **NetEvolve.Pulse.Tests.Unit** — Unit coverage for all mediator behaviors, interceptors, transports, and providers ([tests/NetEvolve.Pulse.Tests.Unit](tests/NetEvolve.Pulse.Tests.Unit))
- **NetEvolve.Pulse.Tests.Integration** — Integration scenarios, pipeline validation, and database-backed outbox tests ([tests/NetEvolve.Pulse.Tests.Integration](tests/NetEvolve.Pulse.Tests.Integration))
- **NetEvolve.Pulse.SourceGeneration.Tests.Unit** — Unit tests for the Roslyn source generator, verified with snapshot testing ([tests/NetEvolve.Pulse.SourceGeneration.Tests.Unit](tests/NetEvolve.Pulse.SourceGeneration.Tests.Unit))

## Features

- Typed CQRS mediator with single-handler enforcement for commands and queries, plus fan-out event dispatch
- Interceptor pipeline for logging, metrics, tracing, validation, retries, and other cross-cutting concerns via `IMediatorBuilder`
- **Distributed query caching** via `ICacheableQuery<TResponse>` and `AddQueryCaching()` — transparent `IDistributedCache` integration with serialization through `JsonSerializerOptions` and absolute/sliding expiration via `QueryCachingOptions`
- **Stream queries** via `IStreamQueryHandler<TQuery, TResponse>` and `StreamQueryAsync`, exposed over HTTP with `MapStreamQuery`, over SignalR with `MapStreamQueryHub`, and over gRPC with `MapStreamQueryGrpc`
- **Outbox pattern** with background processor for reliable event delivery via `AddOutbox()`
- **In-process queues** via `IQueueHandler<TItem>` with FIFO, LIFO, delayed and deduplicating processing (see [In-Process Queues](src/NetEvolve.Pulse/README.md#in-process-queues))
- **Broker queues**: the same `IQueueHandler<TItem>` on RabbitMQ, Azure Service Bus or Azure Queue Storage, across processes and restarts (see [Broker Queues](src/NetEvolve.Pulse/README.md#broker-queues) for the disciplines per provider)
- **Inspector endpoints** for operations: `MapOutboxInspector`, `MapAuditInspector`, and `MapCommandDeadLetterInspector` expose outbox messages, the audit trail, and command dead letters
- **Audit trail, command dead letter store, and idempotency** to record handled messages, keep failed commands for replay, and enforce at-most-once command execution through persistence providers
- **NativeAOT and trimming compatibility** for the core mediator pipeline, verified on every pull request (see [NativeAOT and Trimming](src/NetEvolve.Pulse/README.md#nativeaot-and-trimming))
- OpenTelemetry-friendly hooks through `AddActivityAndMetrics()` and TimeProvider-aware flows for deterministic testing and scheduling
- Minimal DI setup with `services.AddPulse(...)`, scoped lifetimes, and opt-in configurators per application
- Contracts in `NetEvolve.Pulse.Extensibility` for framework-agnostic use or deep integration with ASP.NET Core
- **ASP.NET Core Minimal API integration** via `NetEvolve.Pulse.AspNetCore`: map commands and queries directly to HTTP endpoints with `MapCommand<TCommand, TResponse>()`, `MapCommand<TCommand>()`, `MapQuery<TQuery, TResponse>()`, and `MapStreamQuery<TQuery, TResponse>()` — no boilerplate lambdas needed
- **FluentValidation integration** via `AddFluentValidation()` — automatic pre-handler validation with failure aggregation and pass-through when no validators are registered
- **HTTP correlation propagation** via `AddHttpCorrelationEnrichment()` — zero-effort correlation ID forwarding from HTTP headers into every mediator request and event
- **Source generation** via `NetEvolve.Pulse.SourceGeneration` — `[PulseHandler]` and `[PulseHandler<TMessage>]` attributes generate compile-time DI registrations with configurable lifetimes; multi-interface handlers share a single instance within the configured lifetime; PULSE001–PULSE007 diagnostics
- Parallel event dispatch with cancellation support to keep handlers responsive under load
- Built-in primitives like `Void` to simplify command semantics without return values
- **Multiple persistence providers**: Entity Framework Core, SQL Server ADO.NET, PostgreSQL ADO.NET, MySQL ADO.NET, SQLite embedded, MongoDB, Azure Cosmos DB, and Redis (idempotency store)
- **Multiple transport providers**: Azure Queue Storage, Azure Service Bus, Dapr pub/sub, RabbitMQ, Apache Kafka, and Redis Streams
- **Polly v8 integration** for retry, circuit breaker, timeout, bulkhead, and fallback strategies
- **Pluggable serialization** via `IPayloadSerializer` — default System.Text.Json implementation with full override capability for custom serializers (Newtonsoft.Json, MessagePack, etc.)

## Getting Started

### Prerequisites

- [.NET SDK 11.0](https://dotnet.microsoft.com/download) or higher (solution targets .NET 10 and .NET 11)
- [Git](https://git-scm.com/) for source control
- [Visual Studio Code](https://code.visualstudio.com/) or [Visual Studio 2022](https://visualstudio.microsoft.com/) for development

### Installation

1. Clone the repository:

   ```bash
   git clone https://github.com/dailydevops/pulse.git
   cd pulse
   ```

2. Restore dependencies:

   ```bash
   dotnet restore
   ```

3. Build the solution:

   ```bash
   dotnet build
   ```

4. Run tests to verify the setup:

   ```bash
   dotnet test
   ```

### Quick Use

Install from NuGet and register the mediator:

```bash
dotnet add package NetEvolve.Pulse
```

```csharp
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse;
using NetEvolve.Pulse.Extensibility;

var services = new ServiceCollection();

services.AddPulse(config => config.AddActivityAndMetrics());
services.AddScoped<ICommandHandler<CreateOrder, OrderCreated>, CreateOrderHandler>();

public record CreateOrder(string Sku) : ICommand<OrderCreated>;
public record OrderCreated(Guid OrderId);

public sealed class CreateOrderHandler : ICommandHandler<CreateOrder, OrderCreated>
{
    public Task<OrderCreated> HandleAsync(CreateOrder command, CancellationToken cancellationToken) =>
        Task.FromResult(new OrderCreated(Guid.NewGuid()));
}
```

### Configuration

- Configure environment variables and connection details as required by your host application when integrating Pulse.
- Align logging and tracing setup with your OpenTelemetry configuration if using `AddActivityAndMetrics()`.
- Add custom configurators (validation, caching, retries) through `IMediatorBuilder` extension methods.

## Development

### Building

```bash
dotnet build
```

### Running Tests

```bash
# Run all tests
dotnet test

# Run a specific test project
dotnet test tests/NetEvolve.Pulse.Tests.Unit
```

### Code Formatting

- Use the repository analyzers and formatters configured in the solution. Run `dotnet format` if enabled in your environment.
- Address diagnostics reported in `diagnostics-*.sarif` files generated by the solution analyzers.

### Project Structure

```text
src/                 # Production libraries
├── NetEvolve.Pulse
├── NetEvolve.Pulse.AspNetCore
├── NetEvolve.Pulse.AspNetCore.Grpc
├── NetEvolve.Pulse.AzureQueueStorage
├── NetEvolve.Pulse.AzureServiceBus
├── NetEvolve.Pulse.CosmosDb
├── NetEvolve.Pulse.Dapr
├── NetEvolve.Pulse.EntityFramework
├── NetEvolve.Pulse.Extensibility
├── NetEvolve.Pulse.FluentValidation
├── NetEvolve.Pulse.HttpCorrelation
├── NetEvolve.Pulse.Kafka
├── NetEvolve.Pulse.MongoDB
├── NetEvolve.Pulse.MySql
├── NetEvolve.Pulse.Polly
├── NetEvolve.Pulse.PostgreSql
├── NetEvolve.Pulse.RabbitMQ
├── NetEvolve.Pulse.Redis
├── NetEvolve.Pulse.Sagas
├── NetEvolve.Pulse.Sagas.EntityFramework
├── NetEvolve.Pulse.SourceGeneration
├── NetEvolve.Pulse.SQLite
└── NetEvolve.Pulse.SqlServer

samples/             # Sample applications
└── NetEvolve.Pulse.Xample.Aot

tests/               # Test projects
├── NetEvolve.Pulse.Tests.Unit
├── NetEvolve.Pulse.Tests.Integration
└── NetEvolve.Pulse.SourceGeneration.Tests.Unit

templates/           # Documentation templates
```

## Architecture

Pulse centers on a mediator that routes commands, queries, and events through an interceptor pipeline. Handlers run with scoped lifetimes to ensure safe resolution of dependencies per request. Interceptors can enrich context, add validation, or emit telemetry before and after handler execution. Parallel event dispatch keeps fan-out responsive while honoring cancellation tokens.

## Contributing

Contributions are welcome. Review the [Contributing Guidelines](CONTRIBUTING.md) for workflows, coding standards, and pull request expectations. Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/).

## Code of Conduct

This project adheres to the [Code of Conduct](CODE_OF_CONDUCT.md). Please report unacceptable behavior through the channels defined there.

## Documentation

- [NetEvolve.Pulse project docs](src/NetEvolve.Pulse/README.md) for mediator and outbox usage
- [NetEvolve.Pulse.AspNetCore docs](src/NetEvolve.Pulse.AspNetCore/README.md) for Minimal API endpoint mapping
- [NetEvolve.Pulse.AspNetCore.Grpc docs](src/NetEvolve.Pulse.AspNetCore.Grpc/README.md) for gRPC server-streaming queries
- [NetEvolve.Pulse.AzureQueueStorage docs](src/NetEvolve.Pulse.AzureQueueStorage/README.md) for Azure Queue Storage outbox transport
- [NetEvolve.Pulse.AzureServiceBus docs](src/NetEvolve.Pulse.AzureServiceBus/README.md) for Azure Service Bus outbox transport
- [NetEvolve.Pulse.CosmosDb docs](src/NetEvolve.Pulse.CosmosDb/README.md) for Azure Cosmos DB outbox persistence
- [NetEvolve.Pulse.Dapr docs](src/NetEvolve.Pulse.Dapr/README.md) for Dapr pub/sub transport
- [NetEvolve.Pulse.EntityFramework docs](src/NetEvolve.Pulse.EntityFramework/README.md) for Entity Framework outbox persistence
- [NetEvolve.Pulse.Extensibility docs](src/NetEvolve.Pulse.Extensibility/README.md) for contract details
- [NetEvolve.Pulse.FluentValidation docs](src/NetEvolve.Pulse.FluentValidation/README.md) for FluentValidation pipeline integration
- [NetEvolve.Pulse.HttpCorrelation docs](src/NetEvolve.Pulse.HttpCorrelation/README.md) for HTTP correlation ID propagation
- [NetEvolve.Pulse.Kafka docs](src/NetEvolve.Pulse.Kafka/README.md) for Apache Kafka outbox transport
- [NetEvolve.Pulse.MongoDB docs](src/NetEvolve.Pulse.MongoDB/README.md) for MongoDB outbox persistence
- [NetEvolve.Pulse.MySql docs](src/NetEvolve.Pulse.MySql/README.md) for MySQL ADO.NET outbox and idempotency persistence
- [NetEvolve.Pulse.Polly docs](src/NetEvolve.Pulse.Polly/README.md) for Polly resilience policies
- [NetEvolve.Pulse.PostgreSql docs](src/NetEvolve.Pulse.PostgreSql/README.md) for PostgreSQL ADO.NET outbox persistence
- [NetEvolve.Pulse.RabbitMQ docs](src/NetEvolve.Pulse.RabbitMQ/README.md) for RabbitMQ outbox transport
- [NetEvolve.Pulse.Redis docs](src/NetEvolve.Pulse.Redis/README.md) for the Redis idempotency store and Redis Streams transport
- [NetEvolve.Pulse.Sagas docs](src/NetEvolve.Pulse.Sagas/README.md) for sagas / process managers
- [NetEvolve.Pulse.Sagas.EntityFramework docs](src/NetEvolve.Pulse.Sagas.EntityFramework/README.md) for Entity Framework saga persistence
- [NetEvolve.Pulse.SourceGeneration docs](src/NetEvolve.Pulse.SourceGeneration/README.md) for source generation and `[PulseHandler]` attribute
- [NetEvolve.Pulse.SQLite docs](src/NetEvolve.Pulse.SQLite/README.md) for SQLite embedded outbox persistence
- [NetEvolve.Pulse.SqlServer docs](src/NetEvolve.Pulse.SqlServer/README.md) for SQL Server ADO.NET outbox persistence
- [NetEvolve.Pulse.Xample.Aot sample](samples/NetEvolve.Pulse.Xample.Aot) for the NativeAOT smoke application
- [Contributing Guidelines](CONTRIBUTING.md) and [Code of Conduct](CODE_OF_CONDUCT.md)

## Versioning

This solution uses [GitVersion](https://gitversion.net/) for automated semantic versioning informed by [Conventional Commits](https://www.conventionalcommits.org/). Version numbers are derived from Git history during CI builds.

## Support

- File bugs or request features via [GitHub Issues](https://github.com/dailydevops/pulse/issues)
- Review existing documentation in this repository before opening new issues
- For security concerns, use private disclosure channels as described in the issue templates (if available)

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.

---

> [!NOTE]
> **Made with ❤️ by the NetEvolve Team**
> Visit us at [https://daily-devops.net](https://daily-devops.net) for more information about our services and solutions.
