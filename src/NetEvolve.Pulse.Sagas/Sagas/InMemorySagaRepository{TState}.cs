namespace NetEvolve.Pulse.Sagas;

using System.Collections.Concurrent;

/// <summary>
/// Thread-safe, non-durable <see cref="ISagaRepository{TState}"/> for tests and simple scenarios.
/// </summary>
/// <typeparam name="TState">The type of the saga state.</typeparam>
/// <remarks>
/// Object references are stored, not copies. Changes made to loaded state are visible to later loads even if it
/// was never saved, for example when a saga handler failed. A durable repository behaves differently.
/// </remarks>
public sealed class InMemorySagaRepository<TState> : ISagaRepository<TState>
    where TState : class, ISagaState
{
    private readonly ConcurrentDictionary<Guid, TState> _states = new();

    /// <inheritdoc />
    public Task<TState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult(_states.GetValueOrDefault(correlationId));
    }

    /// <inheritdoc />
    public Task SaveAsync(Guid correlationId, TState state, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);

        _states[correlationId] = state;

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = _states.TryRemove(correlationId, out _);

        return Task.CompletedTask;
    }
}
