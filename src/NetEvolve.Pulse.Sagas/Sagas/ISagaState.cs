namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// Marker interface for typed saga state.
/// </summary>
/// <remarks>
/// Every saga type needs its own state type, because <see cref="ISagaRepository{TState}"/> identifies records by
/// state type and correlation identifier.
/// </remarks>
public interface ISagaState;
