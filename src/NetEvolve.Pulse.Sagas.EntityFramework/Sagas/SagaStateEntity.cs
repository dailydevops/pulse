namespace NetEvolve.Pulse.Sagas;

/// <summary>
/// The persisted representation of one saga instance. All saga types share one table, keyed by
/// (<see cref="SagaType"/>, <see cref="CorrelationId"/>).
/// </summary>
public sealed class SagaStateEntity
{
    /// <summary>
    /// Gets or sets the full name of the saga state type.
    /// </summary>
    public required string SagaType { get; set; }

    /// <summary>
    /// Gets or sets the correlation identifier of the saga instance.
    /// </summary>
    public required Guid CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the saga state serialized as JSON.
    /// </summary>
    public required string StateJson { get; set; }

    /// <summary>
    /// Gets or sets the time the saga state was first saved.
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Gets or sets the time the saga state was last saved.
    /// </summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
