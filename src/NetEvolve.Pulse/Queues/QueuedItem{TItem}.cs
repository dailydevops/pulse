namespace NetEvolve.Pulse.Queues;

/// <summary>
/// A pending item of a queue.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public sealed class QueuedItem<TItem>
{
    internal QueuedItem(TItem item, DateTimeOffset dueAt, long sequence, string? key)
    {
        Item = item;
        DueAt = dueAt;
        Sequence = sequence;
        Key = key;
    }

    /// <summary>Gets the item.</summary>
    public TItem Item { get; }

    /// <summary>Gets the time from which the item is eligible.</summary>
    public DateTimeOffset DueAt { get; }

    internal long Sequence { get; }

    internal string? Key { get; }
}
