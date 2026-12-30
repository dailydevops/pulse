namespace NetEvolve.Pulse.Queues;

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Options of one queue. The values are validated when the queue is registered.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public class QueueOptions<TItem>
{
    internal Func<IServiceProvider, QueueProcessor<TItem>> ProcessorFactory { get; private set; } =
        static _ => new FifoQueueProcessor<TItem>();

    private bool _fifo = true;

    // The default configuration needs neither an ordered store nor a lock per item, see ChannelQueue.
    internal virtual bool IsPlainFifo => _fifo && Capacity is null && DeduplicationKey is null;

    /// <summary>
    /// Gets or sets the maximum number of pending items, including delayed ones, or <see langword="null"/> (default)
    /// for an unbounded queue.
    /// </summary>
    public int? Capacity { get; set; }

    /// <summary>
    /// Gets or sets the behavior of a queue with a <see cref="Capacity"/> that is full.
    /// Default: <see cref="QueueFullMode.Wait"/>.
    /// </summary>
    public QueueFullMode FullMode { get; set; }

    /// <summary>
    /// Gets or sets the deduplication key selector. While an item with a key is pending, further items with the same
    /// key are ignored. Keys are compared ordinally. <see langword="null"/> disables deduplication.
    /// </summary>
    public Func<TItem, string>? DeduplicationKey { get; set; }

    /// <summary>Gets or sets the number of retries after a failed attempt. Default: 3.</summary>
    public int MaxRetryCount { get; set; } = 3;

    /// <summary>
    /// Gets or sets the delay before the first retry; it doubles with every further retry, up to one hour.
    /// The queue waits during the delay, which preserves its order. Default: one second.
    /// </summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Gets or sets the callback for items that still fail after all retries. It receives a scoped service provider,
    /// the item and the last exception. Without a callback the item is logged and discarded.
    /// </summary>
    public Func<IServiceProvider, TItem, Exception, CancellationToken, Task>? OnFailed { get; set; }

    /// <summary>
    /// Gets or sets how long pending eligible items are still processed on shutdown.
    /// <see cref="TimeSpan.Zero"/> cancels running work and discards everything; values above one day are treated as
    /// one day. Default: five seconds.
    /// </summary>
    public TimeSpan ShutdownDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Processes items in the order in which they were enqueued (default).</summary>
    /// <returns>These options for chaining.</returns>
    public QueueOptions<TItem> UseFifo()
    {
        ProcessorFactory = static _ => new FifoQueueProcessor<TItem>();
        _fifo = true;
        return this;
    }

    /// <summary>Processes the item that was enqueued last first.</summary>
    /// <returns>These options for chaining.</returns>
    public QueueOptions<TItem> UseLifo()
    {
        ProcessorFactory = static _ => new LifoQueueProcessor<TItem>();
        _fifo = false;
        return this;
    }

    /// <summary>
    /// Uses a custom order. The processor is resolved from the root service provider if registered, otherwise created
    /// with constructor injection; one instance serves the queue.
    /// </summary>
    /// <typeparam name="TProcessor">The processor type.</typeparam>
    /// <returns>These options for chaining.</returns>
    public QueueOptions<TItem> UseProcessor<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TProcessor
    >()
        where TProcessor : QueueProcessor<TItem>
    {
        ProcessorFactory = static provider => ActivatorUtilities.GetServiceOrCreateInstance<TProcessor>(provider);
        _fifo = false;
        return this;
    }

    internal virtual void Validate()
    {
        if (Capacity is { } capacity)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1, nameof(Capacity));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(MaxRetryCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(RetryBaseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(ShutdownDrainTimeout, TimeSpan.Zero);
    }
}
