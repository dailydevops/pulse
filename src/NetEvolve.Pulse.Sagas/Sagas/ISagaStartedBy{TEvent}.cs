namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// Marks a saga class as being started by <typeparamref name="TEvent"/>.
/// </summary>
/// <typeparam name="TEvent">The event type which may start a new saga instance.</typeparam>
/// <remarks>
/// Other events are ignored while no state exists for their <see cref="ISagaEvent.SagaId"/>. The marker does not
/// handle the event; an <see cref="ISagaHandler{TSaga,TEvent}"/> is required for that.
/// </remarks>
public interface ISagaStartedBy<in TEvent>
    where TEvent : ISagaEvent;
