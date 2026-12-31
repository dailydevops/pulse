namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// Determines when a saga is complete and its state can be removed.
/// </summary>
/// <typeparam name="TState">The type of the saga state.</typeparam>
/// <remarks>
/// Register an implementation in the service collection. Without a registration, sagas of this state type never
/// complete. Completion is recorded by removing the state, so a later event with the same correlation identifier
/// starts a new saga.
/// </remarks>
public interface ISagaCompletionPolicy<in TState>
    where TState : class, ISagaState
{
    /// <summary>
    /// Determines whether the saga is complete.
    /// </summary>
    /// <param name="state">The state after the handlers ran.</param>
    /// <returns><see langword="true"/> if the saga is complete; otherwise <see langword="false"/>.</returns>
    bool IsComplete(TState state);
}
