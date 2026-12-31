namespace NetEvolve.Pulse.Sagas;

using NetEvolve.Pulse.Extensibility;

/// <summary>
/// An event which belongs to a saga instance.
/// </summary>
public interface ISagaEvent : IEvent
{
    /// <summary>
    /// Gets the identifier of the saga instance. Must not be <see cref="Guid.Empty"/>.
    /// </summary>
    Guid SagaId { get; }
}
