namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Options of a single enqueue operation. Set at most one of the properties.
/// </summary>
public sealed record QueueEnqueueOptions
{
    /// <summary>Gets the non-negative time to wait before the item becomes eligible.</summary>
    public TimeSpan? Delay { get; init; }

    /// <summary>Gets the earliest time at which the item is processed. A time in the past means immediately.</summary>
    public DateTimeOffset? DueAt { get; init; }
}
