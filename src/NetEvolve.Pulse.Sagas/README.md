# NetEvolve.Pulse.Sagas

[![NuGet Version](https://img.shields.io/nuget/v/NetEvolve.Pulse.Sagas.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Sagas/)
[![NuGet Downloads](https://img.shields.io/nuget/dt/NetEvolve.Pulse.Sagas.svg)](https://www.nuget.org/packages/NetEvolve.Pulse.Sagas/)
[![License](https://img.shields.io/github/license/dailydevops/pulse.svg)](https://github.com/dailydevops/pulse/blob/main/LICENSE)

Saga / process manager support for the Pulse mediator: coordinate multi-step business processes by reacting to events, keeping typed state per saga instance and dispatching follow-up commands.

## Installation

```bash
dotnet add package NetEvolve.Pulse.Sagas
```

## Quick Start

```csharp
public sealed record OrderPlaced(Guid SagaId) : ISagaEvent
{
    public string? CausationId { get; set; }
    public string? CorrelationId { get; set; }
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public DateTimeOffset? PublishedAt { get; set; }
}

public sealed record PaymentReceived(Guid SagaId) : ISagaEvent
{
    public string? CausationId { get; set; }
    public string? CorrelationId { get; set; }
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public DateTimeOffset? PublishedAt { get; set; }
}

public sealed class OrderState : ISagaState
{
    public bool Paid { get; set; }
}

public sealed class OrderSaga(IMediator mediator)
    : ISaga<OrderState>,
        ISagaStartedBy<OrderPlaced>,
        ISagaHandler<OrderSaga, OrderPlaced>,
        ISagaHandler<OrderSaga, PaymentReceived>
{
    public Guid CorrelationId { get; private set; }

    public OrderState State { get; private set; } = new();

    public void Initialize(Guid correlationId, OrderState state) => (CorrelationId, State) = (correlationId, state);

    public Task HandleAsync(OrderSaga saga, OrderPlaced message, CancellationToken cancellationToken = default) =>
        mediator.SendAsync(new ChargePayment(saga.CorrelationId), cancellationToken);

    public Task HandleAsync(OrderSaga saga, PaymentReceived message, CancellationToken cancellationToken = default)
    {
        saga.State.Paid = true;
        return Task.CompletedTask;
    }
}

public sealed class OrderCompletion : ISagaCompletionPolicy<OrderState>
{
    public bool IsComplete(OrderState state) => state.Paid;
}

services.AddPulse(c => c.AddSagas(s =>
{
    s.RegisterSaga<OrderSaga, OrderState>();
    s.Services.AddSingleton<ISagaCompletionPolicy<OrderState>, OrderCompletion>();
}));
```

`ChargePayment` is an ordinary `ICommand` with its own handler.

## Behavior

- **Identity**: the saga instance is selected by `ISagaEvent.SagaId`. It is independent of `IEvent.CorrelationId`. `Guid.Empty` throws `InvalidOperationException`.
- **Start**: only events named by `ISagaStartedBy<TEvent>` on the saga class create a new instance. Other events without state are ignored.
- **Handlers**: the saga class may implement `ISagaHandler<TSaga, TEvent>` itself. Further handlers are registered through `SagaBuilder.Services` and run after it. Handlers must change the `saga` argument they receive.
- **Exact event types**: `ISagaHandler<TSaga, TEvent>` and `ISagaStartedBy<TEvent>` apply to the published event type only, not to types derived from it, whether the saga class or a separate class implements the handler. The published type is the `TEvent` of `PublishAsync<TEvent>`.
- **Order**: sagas run after all regular event handlers, inside the event interceptor pipeline. If a regular handler fails, sagas are skipped.
- **Persistence**: state is saved after all handlers of a saga succeed, then the completion policy is evaluated and completed state is deleted. A late or duplicate starting event therefore starts a new instance.
- **Failures**: a failing saga is not saved; other sagas handling the same event still run.
- **Nested publishes**: an event published by a saga handler for the same instance works on the same state object. Every level saves the state and evaluates completion as soon as its own handlers have succeeded.
- **Partial progress**: a level whose handlers throw does not save, but whatever inner levels already saved remains. Because the state object is shared, an inner save also contains the changes the outer levels made before publishing, even if an outer level fails later. If an outer handler catches the exception of an inner level and succeeds, its save also contains the changes of the failed level.
- **Completion inside a nested publish**: the outer levels do not save afterwards, so the removed saga does not come back. Their later changes are discarded.
- **State types**: each saga needs its own `ISagaState` type.

## Repositories

`InMemorySagaRepository<TState>` is the default. It is not durable and stores object references, so changes made by a failed handler to existing state remain visible. For durable storage use [NetEvolve.Pulse.Sagas.EntityFramework](../NetEvolve.Pulse.Sagas.EntityFramework/README.md) or register your own `ISagaRepository<TState>`.

## Limitations

- No locking or optimistic concurrency: concurrent events for the same saga instance can overwrite each other.
- No timeouts and no compensation.
