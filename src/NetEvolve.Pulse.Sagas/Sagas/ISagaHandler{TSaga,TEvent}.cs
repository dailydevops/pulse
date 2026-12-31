namespace NetEvolve.Pulse.Sagas;

using NetEvolve.Pulse.Extensibility;

/// <summary>
/// Reacts to an event on behalf of a saga by mutating its state and optionally dispatching commands or events
/// through <see cref="IMediator"/>.
/// </summary>
/// <typeparam name="TSaga">The saga type.</typeparam>
/// <typeparam name="TEvent">The event type.</typeparam>
/// <remarks>
/// Either the saga class implements this interface itself, which needs no further registration, or separate
/// handler classes are registered in the service collection. All state changes must be made on the
/// <c>saga</c> argument, which is the initialized instance.
/// <para>
/// The event type is matched exactly: a handler for a base event type does not receive derived events.
/// </para>
/// </remarks>
public interface ISagaHandler<in TSaga, TEvent>
    where TEvent : ISagaEvent
{
    /// <summary>
    /// Handles the event for the given saga instance.
    /// </summary>
    /// <param name="saga">The initialized saga instance.</param>
    /// <param name="message">The published event.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task HandleAsync(TSaga saga, TEvent message, CancellationToken cancellationToken = default);
}
