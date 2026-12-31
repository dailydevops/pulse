namespace NetEvolve.Pulse.Queues;

/// <summary>
/// Takes messages from a broker queue. Each message stays on the broker until it is settled, so that it is
/// delivered at least once.
/// </summary>
/// <remarks>
/// Used by one worker at a time. Disposing returns all unsettled messages to the broker; it may be called more than
/// once and while another call is pending. An implementation keeps the lock of an unsettled message alive if the
/// broker expires locks.
/// </remarks>
public interface IQueueReceiver : IAsyncDisposable
{
    /// <summary>
    /// Waits for the next message. Canceling must not lose a message.
    /// </summary>
    /// <param name="cancellationToken">A token to stop waiting.</param>
    /// <returns>The message.</returns>
    ValueTask<QueueBrokerMessage> ReceiveAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes the message from the queue after it has been consumed.</summary>
    /// <param name="message">A message of this receiver.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    ValueTask CompleteAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default);

    /// <summary>Returns the message to the queue. The message keeps its place in the queue.</summary>
    /// <param name="message">A message of this receiver.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    ValueTask AbandonAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default);

    /// <summary>Moves the message to the dead-letter queue.</summary>
    /// <param name="message">A message of this receiver.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    ValueTask DeadLetterAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default);
}
