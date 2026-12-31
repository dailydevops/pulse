namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// The behavior of a bounded queue that is full.
/// </summary>
public enum QueueFullMode
{
    /// <summary>The producer waits until there is room.</summary>
    Wait = 0,

    /// <summary>A <see cref="QueueFullException"/> is thrown.</summary>
    Reject = 1,

    /// <summary>
    /// The pending item that was enqueued first is discarded, even if it is delayed and not yet due.
    /// </summary>
    DropOldest = 2,
}
