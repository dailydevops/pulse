namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// A saga (process manager) coordinating a multi-step business process.
/// </summary>
/// <typeparam name="TState">The type of the persisted saga state.</typeparam>
/// <remarks>
/// A new saga instance is resolved and initialized for every processed event; only <see cref="State"/> is persisted.
/// </remarks>
public interface ISaga<TState>
    where TState : class, ISagaState
{
    /// <summary>
    /// Gets the identifier correlating all events belonging to this saga instance.
    /// </summary>
    Guid CorrelationId { get; }

    /// <summary>
    /// Gets the current state of the saga.
    /// </summary>
    TState State { get; }

    /// <summary>
    /// Assigns the identifier and state. Called by the saga engine before any handler is invoked.
    /// </summary>
    /// <param name="correlationId">The correlation identifier.</param>
    /// <param name="state">The loaded state, or a new instance if the saga is starting.</param>
    void Initialize(Guid correlationId, TState state);
}
