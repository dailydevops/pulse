namespace NetEvolve.Pulse.Queues;

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Options of one queue. The values are validated when the queue is registered.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public sealed class QueueOptions<TItem>
{
    internal Func<IServiceProvider, QueueProcessor<TItem>> ProcessorFactory { get; private set; } =
        static _ => new FifoQueueProcessor<TItem>();

    // FIFO queues need no sorted store, see ChannelQueue.
    internal bool IsFifo { get; private set; } = true;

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
    /// the item and the last exception. The failure is logged in any case. Afterwards an in-process queue discards the
    /// item, and a broker queue moves it to the dead-letter queue of the broker.
    /// </summary>
    public Func<IServiceProvider, TItem, Exception, CancellationToken, Task>? OnFailed { get; set; }

    /// <summary>
    /// Gets or sets how long pending eligible items are still processed on shutdown.
    /// <see cref="TimeSpan.Zero"/> cancels running work and discards everything; values above one day are treated as
    /// one day. Default: five seconds. A broker queue only lets the running attempt finish within this time; all
    /// other items stay on the broker.
    /// </summary>
    public TimeSpan ShutdownDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Processes items in the order in which they were enqueued (default).</summary>
    /// <returns>These options for chaining.</returns>
    public QueueOptions<TItem> UseFifo()
    {
        ProcessorFactory = static _ => new FifoQueueProcessor<TItem>();
        IsFifo = true;
        return this;
    }

    /// <summary>Processes the item that was enqueued last first.</summary>
    /// <returns>These options for chaining.</returns>
    public QueueOptions<TItem> UseLifo()
    {
        ProcessorFactory = static _ => new LifoQueueProcessor<TItem>();
        IsFifo = false;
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
        IsFifo = typeof(TProcessor) == typeof(FifoQueueProcessor<TItem>);
        return this;
    }

    // The minimum time between the starts of two new items; null without a rate limit.
    internal TimeSpan? RateLimitInterval { get; private set; }

    /// <summary>
    /// Limits how many new items are started per period. The starts are spaced evenly, one every
    /// <paramref name="period"/> / <paramref name="permits"/>, without bursts; retries do not count. The limit also
    /// applies while draining on shutdown. The resolution of the system timers limits high rates. Only for
    /// in-process queues. Default: no limit.
    /// </summary>
    /// <param name="permits">The number of items per period, at least one.</param>
    /// <param name="period">The period, greater than zero.</param>
    /// <returns>These options for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range.</exception>
    public QueueOptions<TItem> UseRateLimit(int permits, TimeSpan period)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(permits, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);

        RateLimitInterval = period / permits;
        return this;
    }

    internal QueueBrokerOptions? Broker { get; private set; }

    /// <summary>
    /// Keeps the items on a message broker instead of in process. Broker packages offer it as
    /// <c>UseRabbitMq</c> and similar methods.
    /// </summary>
    /// <param name="broker">The options of the broker queue.</param>
    /// <returns>These options for chaining.</returns>
    public QueueOptions<TItem> UseBroker(QueueBrokerOptions broker)
    {
        ArgumentNullException.ThrowIfNull(broker);

        Broker = broker;
        return this;
    }

    internal void Validate()
    {
        if (Capacity is { } capacity)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1, nameof(Capacity));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(MaxRetryCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(RetryBaseDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(ShutdownDrainTimeout, TimeSpan.Zero);

        if (Broker is { } broker)
        {
            ValidateBroker(broker);
        }
    }

    // A broker queue takes over nothing that only the in-process store can do.
    private void ValidateBroker(QueueBrokerOptions broker)
    {
        var unsupported =
            !IsFifo ? "LIFO and custom processors"
            : Capacity is not null ? nameof(Capacity)
            : DeduplicationKey is not null ? nameof(DeduplicationKey)
            : RateLimitInterval is not null ? nameof(UseRateLimit)
            : broker.StrictOrder && !broker.SupportsStrictOrder ? nameof(broker.StrictOrder)
            : broker.UseDelay && !broker.SupportsDelay ? nameof(broker.UseDelay)
            : null;

        if (unsupported is not null)
        {
            throw new NotSupportedException($"The broker queue of '{typeof(TItem)}' does not support {unsupported}.");
        }
    }
}
