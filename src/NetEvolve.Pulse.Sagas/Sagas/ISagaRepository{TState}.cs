namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// Loads and persists saga state by correlation identifier.
/// </summary>
/// <typeparam name="TState">The type of the saga state.</typeparam>
public interface ISagaRepository<TState>
    where TState : class, ISagaState
{
    /// <summary>
    /// Loads the state of a saga.
    /// </summary>
    /// <param name="correlationId">The correlation identifier.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The persisted state, or <see langword="null"/> if none exists.</returns>
    Task<TState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts or updates the state of a saga.
    /// </summary>
    /// <param name="correlationId">The correlation identifier.</param>
    /// <param name="state">The state to persist.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task SaveAsync(Guid correlationId, TState state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the state of a saga. Removing a saga which does not exist is not an error.
    /// </summary>
    /// <param name="correlationId">The correlation identifier.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default);
}
