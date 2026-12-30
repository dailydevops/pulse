namespace NetEvolve.Pulse.Sagas;

using Microsoft.Extensions.DependencyInjection;

internal sealed class SagaRegistration<TSaga, TState> : SagaRegistration
    where TSaga : class, ISaga<TState>
    where TState : class, ISagaState, new()
{
    // Flows only into calls made by the current handlers, so nested publishes see the outer state while
    // unrelated concurrent publishes do not.
    private readonly AsyncLocal<InFlight?> _inFlight = new();

    public override Type SagaType => typeof(TSaga);

    public override Type StateType => typeof(TState);

    public override bool Handles<TEvent>(IServiceProvider serviceProvider) =>
        typeof(ISagaHandler<TSaga, TEvent>).IsAssignableFrom(typeof(TSaga))
        || serviceProvider.GetServices<ISagaHandler<TSaga, TEvent>>().Any();

    public override async Task ProcessAsync<TEvent>(
        IServiceProvider serviceProvider,
        TEvent message,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sagaId = message.SagaId;
        if (sagaId == Guid.Empty)
        {
            throw new InvalidOperationException(
                $"Event '{typeof(TEvent).Name}' handled by saga '{typeof(TSaga).Name}' has an empty SagaId."
            );
        }

        var current = _inFlight.Value;
        while (current is not null && (current.Completed || current.SagaId != sagaId))
        {
            current = current.Parent;
        }

        // Nested publish: work on the outer state. The outermost level persists it, once.
        if (current is not null)
        {
            await InvokeAsync(serviceProvider, sagaId, current.State, message, cancellationToken).ConfigureAwait(false);
            return;
        }

        var repository = serviceProvider.GetRequiredService<ISagaRepository<TState>>();
        var state = await repository.LoadAsync(sagaId, cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            if (!typeof(ISagaStartedBy<TEvent>).IsAssignableFrom(typeof(TSaga)))
            {
                return;
            }

            state = new TState();
        }

        var inFlight = new InFlight(sagaId, state, _inFlight.Value);
        _inFlight.Value = inFlight;

        try
        {
            await InvokeAsync(serviceProvider, sagaId, state, message, cancellationToken).ConfigureAwait(false);
            await repository.SaveAsync(sagaId, state, cancellationToken).ConfigureAwait(false);

            if (serviceProvider.GetService<ISagaCompletionPolicy<TState>>()?.IsComplete(state) == true)
            {
                await repository.DeleteAsync(sagaId, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Work started by a handler but not awaited must not attach to a finished saga.
            inFlight.Completed = true;
        }
    }

    private static async Task InvokeAsync<TEvent>(
        IServiceProvider serviceProvider,
        Guid sagaId,
        TState state,
        TEvent message,
        CancellationToken cancellationToken
    )
        where TEvent : ISagaEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        var saga = serviceProvider.GetRequiredService<TSaga>();
        saga.Initialize(sagaId, state);

        if (saga is ISagaHandler<TSaga, TEvent> self)
        {
            await self.HandleAsync(saga, message, cancellationToken).ConfigureAwait(false);
        }

        foreach (var handler in serviceProvider.GetServices<ISagaHandler<TSaga, TEvent>>())
        {
            // The saga itself has already been invoked above.
            if (handler.GetType() != typeof(TSaga))
            {
                await handler.HandleAsync(saga, message, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class InFlight(Guid sagaId, TState state, InFlight? parent)
    {
        public Guid SagaId { get; } = sagaId;

        public TState State { get; } = state;

        public InFlight? Parent { get; } = parent;

        public bool Completed { get; set; }
    }
}
