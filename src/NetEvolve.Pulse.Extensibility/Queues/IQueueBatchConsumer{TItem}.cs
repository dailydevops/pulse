namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Application-written consumer of a batched queue. Each attempt runs in its own dependency injection scope.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public interface IQueueBatchConsumer<TItem>
{
    /// <summary>
    /// Consumes a batch of items. An exception causes the whole batch to be retried according to the queue options.
    /// </summary>
    /// <param name="items">The items in the order in which the queue selected them; never empty.</param>
    /// <param name="cancellationToken">Canceled when the shutdown drain time is used up.</param>
    /// <returns>A task representing the operation.</returns>
    Task ConsumeAsync(IReadOnlyList<TItem> items, CancellationToken cancellationToken = default);
}
