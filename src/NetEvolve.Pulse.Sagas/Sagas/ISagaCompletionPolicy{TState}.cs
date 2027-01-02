namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// Determines when a saga is complete and its state can be removed.
/// </summary>
/// <typeparam name="TState">The type of the saga state.</typeparam>
/// <remarks>
/// Register an implementation in the service collection. Without a registration, sagas of this state type never
/// complete. Completion is recorded by removing the state. A later event with the same saga identifier therefore starts
/// a new saga if the saga declares <see cref="ISagaStartedBy{TEvent}"/> for that event type, and is ignored otherwise.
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
