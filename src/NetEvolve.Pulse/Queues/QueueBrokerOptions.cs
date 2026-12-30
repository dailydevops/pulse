namespace NetEvolve.Pulse.Queues;

/// <summary>
/// Options of a queue on a message broker. Each broker package derives from it and declares its capabilities.
/// </summary>
public abstract class QueueBrokerOptions
{
    /// <summary>
    /// Gets or sets the name of the queue on the broker. Default: the full type name of the item.
    /// </summary>
    public string? QueueName { get; set; }

    /// <summary>
    /// Gets or sets whether only one consumer at a time processes the queue, across all instances of the
    /// application. Default: <see langword="false"/>, competing consumers with best-effort order.
    /// </summary>
    public bool StrictOrder { get; set; }

    /// <summary>
    /// Gets or sets whether items are enqueued with a delay or due time. Must be set by the queue that enqueues them.
    /// </summary>
    public bool UseDelay { get; set; }

    /// <summary>Gets a value indicating whether the broker supports <see cref="StrictOrder"/>.</summary>
    protected internal abstract bool SupportsStrictOrder { get; }

    /// <summary>
    /// Gets a value indicating whether the broker supports <see cref="UseDelay"/>. A limitation that is only known
    /// at runtime is reported by <see cref="IQueueBroker.InitializeAsync"/>.
    /// </summary>
    protected internal abstract bool SupportsDelay { get; }

    /// <summary>
    /// Creates the queue on the broker.
    /// </summary>
    /// <param name="services">The root service provider.</param>
    /// <param name="queueName">The resolved name of the queue.</param>
    /// <returns>The broker queue.</returns>
    protected internal abstract IQueueBroker CreateBroker(IServiceProvider services, string queueName);
}
