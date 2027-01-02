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

    // Asks the container whether a handler is registered, without constructing one. The answer may be too
    // generous (open generic registration with unsatisfied constraints); ProcessAsync has the final say.
    public override bool Handles<TEvent>(IServiceProvider serviceProvider) =>
        typeof(ISagaHandler<TSaga, TEvent>).IsAssignableFrom(typeof(TSaga))
        || (
            serviceProvider.GetService<IServiceProviderIsService>() is { } registrations
                ? registrations.IsService(typeof(ISagaHandler<TSaga, TEvent>))
                : serviceProvider.GetServices<ISagaHandler<TSaga, TEvent>>().Any()
        );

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

        // Resolved once per event, so that a transient handler is constructed only once.
        var handlers = serviceProvider.GetServices<ISagaHandler<TSaga, TEvent>>().ToArray();
        if (handlers.Length == 0 && !typeof(ISagaHandler<TSaga, TEvent>).IsAssignableFrom(typeof(TSaga)))
        {
            return;
        }

        var current = _inFlight.Value;
        while (current is not null && (current.Finished || current.Removed || current.SagaId != sagaId))
        {
            current = current.Parent;
        }

        var repository = serviceProvider.GetRequiredService<ISagaRepository<TState>>();

        // A nested publish works on the state object of the outer level instead of loading its own copy.
        var isOutermost = current is null;
        if (current is null)
        {
            var state = await repository.LoadAsync(sagaId, cancellationToken).ConfigureAwait(false);
            if (state is null)
            {
                if (!typeof(ISagaStartedBy<TEvent>).IsAssignableFrom(typeof(TSaga)))
                {
                    return;
                }

                state = new TState();
            }

            current = new InFlight(sagaId, state, _inFlight.Value);
            _inFlight.Value = current;
        }

        try
        {
            await InvokeAsync(serviceProvider, handlers, sagaId, current.State, message, cancellationToken)
                .ConfigureAwait(false);

            // A nested level completed the saga meanwhile: saving now would bring it back.
            if (current.Removed)
            {
                return;
            }

            await repository.SaveAsync(sagaId, current.State, cancellationToken).ConfigureAwait(false);

            if (serviceProvider.GetService<ISagaCompletionPolicy<TState>>()?.IsComplete(current.State) == true)
            {
                await repository.DeleteAsync(sagaId, cancellationToken).ConfigureAwait(false);
                current.Removed = true;
            }
        }
        finally
        {
            // Work started by a handler but not awaited must not attach to a finished saga.
            if (isOutermost)
            {
                current.Finished = true;
            }
        }
    }

    private static async Task InvokeAsync<TEvent>(
        IServiceProvider serviceProvider,
        ISagaHandler<TSaga, TEvent>[] handlers,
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

        foreach (var handler in handlers)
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

        public bool Finished { get; set; }

        public bool Removed { get; set; }
    }
}
