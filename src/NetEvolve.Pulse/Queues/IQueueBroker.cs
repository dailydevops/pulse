namespace NetEvolve.Pulse.Queues;

/// <summary>
/// One queue on a message broker. Implemented by the broker packages; created by
/// <see cref="QueueBrokerOptions.CreateBroker"/>, one instance per queue.
/// </summary>
/// <remarks>The receivers are disposed by the queue before the broker is.</remarks>
public interface IQueueBroker : IAsyncDisposable
{
    /// <summary>
    /// Verifies that the broker supports the options of the queue and declares the queue and its dead-letter queue.
    /// </summary>
    /// <remarks>
    /// A broker whose queues are provisioned outside of Pulse, because declaring them would require management
    /// permissions, declares nothing and verifies only what it can with the permissions to send and receive. What it
    /// cannot verify fails on first use.
    /// </remarks>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    /// <exception cref="NotSupportedException">The broker does not support an option of the queue.</exception>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a message. Completes only after the broker has confirmed that it stored the message.
    /// </summary>
    /// <param name="body">The serialized item.</param>
    /// <param name="dueAt">
    /// The earliest delivery time, or <see langword="null"/> for immediate delivery. Only set if the queue declares
    /// <see cref="QueueBrokerOptions.UseDelay"/>.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    Task SendAsync(ReadOnlyMemory<byte> body, DateTimeOffset? dueAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a receiver of the queue. The queue holds at most one of its messages unsettled.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The receiver.</returns>
    Task<IQueueReceiver> CreateReceiverAsync(CancellationToken cancellationToken = default);
}
