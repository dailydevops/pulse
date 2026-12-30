namespace NetEvolve.Pulse.Queues;

/// <summary>
/// Options of one batched queue.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public sealed class BatchQueueOptions<TItem> : QueueOptions<TItem>
{
    /// <summary>Gets or sets the maximum number of items per batch. Default: 10.</summary>
    public int BatchSize { get; set; } = 10;

    /// <summary>
    /// Gets or sets how long an eligible item waits at most for its batch to fill up. Default: one second.
    /// </summary>
    public TimeSpan BatchMaxWait { get; set; } = TimeSpan.FromSeconds(1);

    internal override bool IsPlainFifo => false;

    internal override void Validate()
    {
        base.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(BatchSize, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(BatchMaxWait, TimeSpan.Zero);
    }
}
