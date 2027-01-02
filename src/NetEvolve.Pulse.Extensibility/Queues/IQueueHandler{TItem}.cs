namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// The intake side of a queue: accepts items and keeps them until a processor takes them.
/// </summary>
/// <typeparam name="TItem">The type of the queued items. Deliberately unconstrained; a queue item is not an event.</typeparam>
/// <remarks>
/// Queues are independent of the mediator. <c>PublishAsync</c> never enqueues anything, and enqueuing never invokes
/// an <see cref="IEventHandler{TEvent}"/>.
/// </remarks>
public interface IQueueHandler<in TItem>
{
    /// <summary>
    /// Adds an item to the queue.
    /// </summary>
    /// <param name="item">The item to enqueue.</param>
    /// <param name="options">Per-item options such as a delay, or <see langword="null"/> to make it eligible immediately.</param>
    /// <param name="cancellationToken">A token to cancel the operation, for example while waiting for a full queue.</param>
    /// <returns>A task that completes when the queue has accepted (or collapsed) the item.</returns>
    /// <exception cref="ArgumentNullException">The item is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Both a delay and a due time are set.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The delay is negative.</exception>
    /// <exception cref="QueueFullException">The queue is full and configured with <see cref="QueueFullMode.Reject"/>.</exception>
    /// <exception cref="InvalidOperationException">The queue is shutting down.</exception>
    /// <exception cref="NotSupportedException">
    /// The item is delayed, and the queue keeps its items on a message broker without <c>UseDelay</c>.
    /// </exception>
    Task EnqueueAsync(TItem item, QueueEnqueueOptions? options = null, CancellationToken cancellationToken = default);
}
