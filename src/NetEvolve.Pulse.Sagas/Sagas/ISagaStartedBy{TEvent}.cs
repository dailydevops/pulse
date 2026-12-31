namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// Marks a saga class as being started by <typeparamref name="TEvent"/>.
/// </summary>
/// <typeparam name="TEvent">The event type which may start a new saga instance.</typeparam>
/// <remarks>
/// Other events are ignored while no state exists for their <see cref="ISagaEvent.SagaId"/>. The marker does not
/// handle the event; an <see cref="ISagaHandler{TSaga,TEvent}"/> is required for that. The event type is matched
/// exactly: marking a base event type does not include derived events.
/// </remarks>
public interface ISagaStartedBy<TEvent>
    where TEvent : ISagaEvent;
