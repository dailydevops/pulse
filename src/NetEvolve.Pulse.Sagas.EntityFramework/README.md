# NetEvolve.Pulse.Sagas.EntityFramework

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.Sagas.EntityFramework.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Sagas.EntityFramework/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.Sagas.EntityFramework.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Sagas.EntityFramework/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Entity Framework Core saga state repository for [NetEvolve.Pulse.Sagas](../NetEvolve.Pulse.Sagas/README.md). Saga state is stored as JSON through your own `DbContext` type, with any EF Core database provider.

## Installation

```bash
dotnet add package NetEvolve.Pulse.Sagas.EntityFramework
```

## Quick Start

Apply the table mapping in your context, then generate and apply a migration with your usual EF Core tooling:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder) =>
    modelBuilder.ApplyConfiguration(new SagaStateEntityConfiguration());
```

Register a context factory and select the repository:

```csharp
services.AddDbContextFactory<MyDbContext>(options => options.UseSqlServer(connectionString));

services.AddPulse(c => c.AddSagas(s =>
    s.RegisterSaga<OrderSaga, OrderState>()
     .UseEntityFrameworkRepository<MyDbContext>()));
```

The repository requires an `IDbContextFactory<MyDbContext>` and creates a context per operation. Without one, resolving the repository fails. `AddDbContextFactory` also registers `MyDbContext` itself, so it replaces an `AddDbContext` call.

The repository is used for all sagas. A closed `ISagaRepository<TState>` registration still takes precedence for its state type.

## Storage

All sagas share the table `pulse.SagaState` (providers without schema support ignore the schema):

| Column | Content |
|---|---|
| `SagaType` | Full name of the state type, part of the primary key |
| `CorrelationId` | Saga instance, part of the primary key |
| `StateJson` | State serialized with `System.Text.Json` |
| `CreatedAt` | First save |
| `UpdatedAt` | Latest save |

Renaming or moving a state type, or changing the assembly version of a type argument of a generic state type, changes `SagaType` and orphans existing records.

## Serialization

The options are taken from the first of:

1. The `JsonSerializerOptions` passed to `UseEntityFrameworkRepository`.
2. The `IOptions<JsonSerializerOptions>` configured in the application, for example with `services.Configure<JsonSerializerOptions>(...)`.
3. The defaults of `System.Text.Json`.

The repository works on a copy and does not modify your instance. The copy always writes default and `null` values, whatever `DefaultIgnoreCondition` says, because an omitted value would reload as the initializer of the state property.

> **Warning:** Changing application-wide JSON settings, such as the naming policy or converters, can make stored sagas unreadable or load them with missing values. Pass dedicated options to decouple saga storage from the application settings.

Trimmed and NativeAOT applications must supply a source-generated context:

```csharp
s.UseEntityFrameworkRepository<MyDbContext>(
    new JsonSerializerOptions { TypeInfoResolver = SagaJsonContext.Default });
```

## Transactions and Concurrency

- Every operation uses its own context, so pending changes of your context are never saved by the repository.
- In turn, saga state cannot share a context or transaction with your aggregates: a saga can be saved although a later change of yours fails, and the other way round.
- There is no optimistic concurrency and no locking: concurrent events for the same saga instance can overwrite each other.
- EF Core itself offers only limited NativeAOT support; see the EF Core documentation.
