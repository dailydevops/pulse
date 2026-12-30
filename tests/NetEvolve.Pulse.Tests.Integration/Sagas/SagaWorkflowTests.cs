namespace NetEvolve.Pulse.Tests.Integration.Sagas;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Sagas;

/// <summary>
/// End-to-end test of a multi-step saga driven purely through <see cref="IMediator"/>.
/// </summary>
[TestGroup("Sagas")]
[Timeout(60_000)]
public sealed class SagaWorkflowTests
{
    [Test]
    public async Task OrderSaga_RunsAllStepsAndCompletes(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSingleton<Log>();
        _ = services.AddPulse(c => c.AddSagas(s => s.RegisterSaga<OrderSaga, OrderState>()));
        _ = services.AddScoped<ICommandHandler<ChargePayment, Extensibility.Void>, ChargePaymentHandler>();
        _ = services.AddScoped<ICommandHandler<ShipOrder, Extensibility.Void>, ShipOrderHandler>();
        _ = services.AddSingleton<ISagaCompletionPolicy<OrderState>, Shipped>();

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using (provider.ConfigureAwait(false))
        {
            var scope = provider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                var orderId = Guid.NewGuid();

                // Placing the order cascades: charge -> PaymentReceived -> ship -> OrderShipped.
                await mediator
                    .PublishAsync(new OrderPlaced { SagaId = orderId }, cancellationToken)
                    .ConfigureAwait(false);

                var state = await scope
                    .ServiceProvider.GetRequiredService<ISagaRepository<OrderState>>()
                    .LoadAsync(orderId, cancellationToken)
                    .ConfigureAwait(false);
                var log = provider.GetRequiredService<Log>();

                _ = await Assert.That(state).IsNull();
                _ = await Assert
                    .That(log.Entries)
                    .IsEquivalentTo(["charge", "ship", "shipped"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
            }
        }
    }

    private sealed class Log
    {
        public List<string> Entries { get; } = [];
    }

    private abstract class OrderEvent : ISagaEvent
    {
        public Guid SagaId { get; init; }
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class OrderPlaced : OrderEvent;

    private sealed class PaymentReceived : OrderEvent;

    private sealed class OrderShipped : OrderEvent;

    private sealed class ChargePayment : ICommand
    {
        public Guid OrderId { get; init; }
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class ShipOrder : ICommand
    {
        public Guid OrderId { get; init; }
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class ChargePaymentHandler(IMediator mediator, Log log)
        : ICommandHandler<ChargePayment, Extensibility.Void>
    {
        public async Task<Extensibility.Void> HandleAsync(
            ChargePayment command,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            log.Entries.Add("charge");
            await mediator
                .PublishAsync(new PaymentReceived { SagaId = command.OrderId }, cancellationToken)
                .ConfigureAwait(false);
            return Extensibility.Void.Completed;
        }
    }

    private sealed class ShipOrderHandler(IMediator mediator, Log log) : ICommandHandler<ShipOrder, Extensibility.Void>
    {
        public async Task<Extensibility.Void> HandleAsync(
            ShipOrder command,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            log.Entries.Add("ship");
            await mediator
                .PublishAsync(new OrderShipped { SagaId = command.OrderId }, cancellationToken)
                .ConfigureAwait(false);
            return Extensibility.Void.Completed;
        }
    }

    private sealed class OrderState : ISagaState
    {
        public bool Paid { get; set; }
        public bool IsShipped { get; set; }
    }

    private sealed class OrderSaga(IMediator mediator, Log log)
        : ISaga<OrderState>,
            ISagaHandler<OrderSaga, OrderPlaced>,
            ISagaHandler<OrderSaga, PaymentReceived>,
            ISagaHandler<OrderSaga, OrderShipped>,
            ISagaStartedBy<OrderPlaced>
    {
        public Guid CorrelationId { get; private set; }

        public OrderState State { get; private set; } = new();

        public void Initialize(Guid correlationId, OrderState state) => (CorrelationId, State) = (correlationId, state);

        public Task HandleAsync(OrderSaga saga, OrderPlaced message, CancellationToken cancellationToken = default) =>
            mediator.SendAsync(new ChargePayment { OrderId = message.SagaId }, cancellationToken);

        public Task HandleAsync(OrderSaga saga, PaymentReceived message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Paid = true;
            return mediator.SendAsync(new ShipOrder { OrderId = message.SagaId }, cancellationToken);
        }

        public Task HandleAsync(OrderSaga saga, OrderShipped message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.IsShipped = saga.State.Paid;
            log.Entries.Add("shipped");
            return Task.CompletedTask;
        }
    }

    private sealed class Shipped : ISagaCompletionPolicy<OrderState>
    {
        public bool IsComplete(OrderState state) => state.IsShipped;
    }
}
