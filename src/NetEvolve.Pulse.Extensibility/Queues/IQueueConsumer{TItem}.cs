namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Application-written consumer of a queue. Each attempt runs in its own dependency injection scope.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public interface IQueueConsumer<in TItem>
{
    /// <summary>
    /// Consumes one item. An exception causes the item to be retried according to the queue options.
    /// </summary>
    /// <param name="item">The item taken from the queue.</param>
    /// <param name="cancellationToken">Canceled when the shutdown drain time is used up.</param>
    /// <returns>A task representing the operation.</returns>
    Task ConsumeAsync(TItem item, CancellationToken cancellationToken = default);
}
