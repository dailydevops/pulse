# NetEvolve.Pulse.Sagas.EntityFramework

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.Sagas.EntityFramework.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Sagas.EntityFramework/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.Sagas.EntityFramework.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Sagas.EntityFramework/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Entity Framework Core saga state repository for [NetEvolve.Pulse.Sagas](../NetEvolve.Pulse.Sagas/README.md). Saga state is stored as JSON in your own `DbContext`, with any EF Core database provider.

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

Register the context and select the repository:

```csharp
services.AddDbContext<MyDbContext>(options => options.UseSqlServer(connectionString));

services.AddPulse(c => c.AddSagas(s =>
    s.RegisterSaga<OrderSaga, OrderState>()
     .UseEntityFrameworkRepository<MyDbContext>()));
```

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

Pass `JsonSerializerOptions` to control serialization. Trimmed and NativeAOT applications must supply a source-generated context:

```csharp
s.UseEntityFrameworkRepository<MyDbContext>(
    new JsonSerializerOptions { TypeInfoResolver = SagaJsonContext.Default });
```

## Transactions and Concurrency

- Saving and deleting call `SaveChangesAsync`, which also writes all other pending changes of the context. Use an explicit transaction to make saga state atomic with further changes.
- There is no optimistic concurrency and no locking: concurrent events for the same saga instance can overwrite each other.
- EF Core itself offers only limited NativeAOT support; see the EF Core documentation.
