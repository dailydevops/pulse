namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Thrown when an item is enqueued into a full queue that uses <see cref="QueueFullMode.Reject"/>.
/// </summary>
public sealed class QueueFullException : InvalidOperationException
{
    /// <summary>Initializes a new instance of the <see cref="QueueFullException"/> class.</summary>
    public QueueFullException()
        : base("The queue is full.") { }

    /// <summary>Initializes a new instance of the <see cref="QueueFullException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public QueueFullException(string message)
        : base(message) { }

    /// <summary>Initializes a new instance of the <see cref="QueueFullException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The cause.</param>
    public QueueFullException(string message, Exception innerException)
        : base(message, innerException) { }
}
