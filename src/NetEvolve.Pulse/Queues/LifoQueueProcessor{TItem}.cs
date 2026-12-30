namespace NetEvolve.Pulse.Queues;

/// <summary>
/// Takes the eligible item that was enqueued last.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public sealed class LifoQueueProcessor<TItem> : QueueProcessor<TItem>
{
    /// <inheritdoc />
    protected internal override QueuedItem<TItem> SelectNext(EligibleItemCollection<TItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Newest;
    }
}
