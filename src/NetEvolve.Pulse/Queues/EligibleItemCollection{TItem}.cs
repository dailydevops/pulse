namespace NetEvolve.Pulse.Queues;

using System.Collections;

/// <summary>
/// The items a <see cref="QueueProcessor{TItem}"/> can choose from, enumerated in the order in which they were enqueued.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public sealed class EligibleItemCollection<TItem> : IReadOnlyCollection<QueuedItem<TItem>>
{
    private readonly SortedSet<QueuedItem<TItem>> _items;

    internal EligibleItemCollection(SortedSet<QueuedItem<TItem>> items) => _items = items;

    /// <inheritdoc />
    public int Count => _items.Count;

    /// <summary>Gets the item that was enqueued first.</summary>
    public QueuedItem<TItem> Oldest => _items.Min!;

    /// <summary>Gets the item that was enqueued last.</summary>
    public QueuedItem<TItem> Newest => _items.Max!;

    /// <inheritdoc />
    public IEnumerator<QueuedItem<TItem>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
