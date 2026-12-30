namespace NetEvolve.Pulse.Queues;

/// <summary>
/// Takes eligible items in the order in which they were enqueued.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public sealed class FifoQueueProcessor<TItem> : QueueProcessor<TItem>
{
    /// <inheritdoc />
    protected internal override QueuedItem<TItem> SelectNext(EligibleItemCollection<TItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Oldest;
    }
}
