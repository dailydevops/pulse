namespace NetEvolve.Pulse.Extensibility;

/// <summary>
/// An event handler which runs after all regular <see cref="IEventHandler{TEvent}"/> instances have completed
/// successfully.
/// </summary>
/// <typeparam name="TEvent">The type of event to handle.</typeparam>
/// <remarks>
/// Register implementations as <see cref="IEventHandler{TEvent}"/>. They run sequentially, inside the event
/// interceptor pipeline, and are not passed to the <see cref="IEventDispatcher"/>. If a regular handler fails,
/// they are skipped.
/// </remarks>
public interface IPostEventHandler<in TEvent> : IEventHandler<TEvent>
    where TEvent : IEvent
{
    /// <summary>
    /// Gets a value indicating whether this handler has work to do for <typeparamref name="TEvent"/>. A handler
    /// returning <see langword="false"/> is treated as not registered.
    /// </summary>
    bool IsApplicable => true;
}
