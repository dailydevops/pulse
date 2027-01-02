namespace NetEvolve.Pulse.Queues;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Items of one queue, and the hosted service that runs its <see cref="QueueProcessor{TItem}"/>.
/// <see cref="ChannelQueue{TItem}"/> replaces the pending items store for FIFO queues.
/// </summary>
internal partial class InMemoryQueue<TItem> : IQueueHandler<TItem>, IHostedService, IDisposable
{
    // Upper bound of one timer; Task.Delay rejects very long delays.
    private static readonly TimeSpan MaxTimer = TimeSpan.FromDays(1);

    private readonly QueueOptions<TItem> _options;
    private readonly QueueExecutor<TItem> _executor;
    private readonly IServiceProvider _services;
    protected readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    protected readonly Lock _lock = new();

    protected readonly SortedSet<QueuedItem<TItem>> _ready = new(
        Comparer<QueuedItem<TItem>>.Create(static (x, y) => x.Sequence.CompareTo(y.Sequence))
    );
    protected readonly SortedSet<QueuedItem<TItem>> _delayed = new(
        Comparer<QueuedItem<TItem>>.Create(
            static (x, y) => x.DueAt == y.DueAt ? x.Sequence.CompareTo(y.Sequence) : x.DueAt.CompareTo(y.DueAt)
        )
    );

    // The delayed items once more in the order of enqueuing. Only a queue that drops the oldest item needs it.
    private readonly SortedSet<QueuedItem<TItem>>? _delayedBySequence;
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _abort = new();

    // Created by the first waiter, so that a change nobody waits for costs nothing.
    private TaskCompletionSource? _changed;
    protected long _sequence;
    protected int _inFlight;
    protected bool _stopping;
    private bool _disposed;
    private Task? _worker;

    // The start of the last new item, only used by the worker.
    private long? _lastStart;

    public InMemoryQueue(
        IServiceProvider services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, TItem, CancellationToken, Task> consume
    )
    {
        _services = services;
        _options = options;
        _executor = new QueueExecutor<TItem>(services, options, consume);
        if (options is { Capacity: not null, FullMode: QueueFullMode.DropOldest })
        {
            _delayedBySequence = new SortedSet<QueuedItem<TItem>>(_ready.Comparer);
        }

        _timeProvider = services.GetRequiredService<TimeProvider>();
        _logger = services.GetRequiredService<ILogger<QueueProcessor<TItem>>>();
    }

    /// <inheritdoc />
    public virtual async Task EnqueueAsync(
        TItem item,
        QueueEnqueueOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        Validate(options);

        var delay = options?.Delay;
        var key = _options.DeduplicationKey?.Invoke(item);

        while (true)
        {
            Task changed;

            lock (_lock)
            {
                ThrowIfStopping();

                if (key is not null && _keys.Contains(key))
                {
                    return;
                }

                // Computed before the queue is changed: an out of range delay must not cost the oldest item.
                var now = _timeProvider.GetUtcNow();
                var due = delay is { } wait ? now + wait : options?.DueAt ?? now;

                if (_options.Capacity is not { } capacity || PendingCount < capacity)
                {
                    Add(item, due, now, key);
                    return;
                }

                if (_options.FullMode == QueueFullMode.Reject)
                {
                    throw new QueueFullException($"The queue of '{typeof(TItem)}' is full.");
                }

                if (_options.FullMode == QueueFullMode.DropOldest)
                {
                    DropOldest();
                    Add(item, due, now, key);
                    return;
                }

                changed = NextChange().Task;
            }

            // ponytail: every change wakes all waiting producers; use a semaphore if many producers block.
            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var processor = _options.ProcessorFactory(_services);
        _worker = Task.Run(() => processor.RunAsync(this, _abort.Token), CancellationToken.None);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AbortAsync();
        }

        return DrainAsync(cancellationToken);
    }

    private async Task DrainAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var discarded = CloseIntake();

        if (_worker is { } worker)
        {
            // A zero timeout cancels right away; very long ones are capped because timers reject them.
            using var drain = new CancellationTokenSource(Cap(_options.ShutdownDrainTimeout), _timeProvider);
            using var onDrainTimeout = drain.Token.Register(_abort.Cancel);
            using var onHostTimeout = cancellationToken.Register(_abort.Cancel);

            // A consumer that ignores its token must not block the shutdown beyond the host's limit.
            _ = await Task.WhenAny(worker, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        }

        DiscardRemaining(discarded);
    }

    // The host is out of time: cancel the running work, discard everything and do not wait.
    private async Task AbortAsync()
    {
        var notYetDue = CloseIntake();
        await _abort.CancelAsync().ConfigureAwait(false);
        DiscardRemaining(notYetDue);
    }

    // Rejects new items, releases waiting producers and discards the items that are not yet due.
    protected virtual int CloseIntake()
    {
        lock (_lock)
        {
            _stopping = true;
            Promote(_timeProvider.GetUtcNow());
            var notYetDue = _delayed.Count;
            _delayed.Clear();
            _delayedBySequence?.Clear();
            Signal();

            return notYetDue;
        }
    }

    private void DiscardRemaining(int discarded)
    {
        lock (_lock)
        {
            discarded += ClearPending() + _inFlight;
        }

        if (discarded > 0)
        {
            LogDiscarded(_logger, discarded, typeof(TItem));
        }
    }

    // Called while the queue is locked.
    protected virtual int ClearPending()
    {
        var pending = _ready.Count;
        _ready.Clear();
        _keys.Clear();

        return pending;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _abort.Cancel();
        _abort.Dispose();
    }

    // Waits for the next item; Found is false if the queue has been stopped and nothing is left.
    internal virtual async ValueTask<(bool Found, TItem Item)> NextAsync(
        QueueProcessor<TItem> processor,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            TimeSpan delay;
            TaskCompletionSource changed;

            lock (_lock)
            {
                Promote(_timeProvider.GetUtcNow());

                if (_ready.Count > 0)
                {
                    var next = processor.SelectNext(new EligibleItemCollection<TItem>(_ready));
                    if (!_ready.Remove(next))
                    {
                        throw new InvalidOperationException("SelectNext must return one of the eligible items.");
                    }

                    Release(next.Key);
                    _inFlight = 1;
                    Signal();

                    return (true, next.Item);
                }

                if (_stopping)
                {
                    return (false, default!);
                }

                // The time may already have passed; the timer then completes right away.
                delay =
                    _delayed.Count > 0
                        ? Cap(_delayed.Min!.DueAt - _timeProvider.GetUtcNow())
                        : Timeout.InfiniteTimeSpan;
                changed = NextChange();
            }

            await WaitAsync(changed, delay, cancellationToken).ConfigureAwait(false);
        }
    }

    // Waits until the rate limit permits the next new item. Returns early if the queue stops with nothing left.
    internal async ValueTask WaitForSlotAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_options.RateLimitInterval is not { } interval || _lastStart is not { } lastStart)
        {
            return;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var remaining = interval - _timeProvider.GetElapsedTime(lastStart);
            TaskCompletionSource changed;

            lock (_lock)
            {
                if (remaining <= TimeSpan.Zero || (_stopping && !HasEligible))
                {
                    return;
                }

                changed = NextChange();
            }

            await WaitAsync(changed, Cap(remaining), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitAsync(TaskCompletionSource changed, TimeSpan delay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var signaled = changed.Task;
        using var timerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timer = Task.Delay(delay, _timeProvider, timerCancellation.Token);
        _ = await Task.WhenAny(signaled, timer).ConfigureAwait(false);
        await timerCancellation.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal async Task ProcessAsync(TItem item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Stamped here and not per attempt, so that retries do not count against the rate limit.
        _lastStart = _timeProvider.GetTimestamp();

        _ = await _executor.ExecuteAsync(item, cancellationToken).ConfigureAwait(false);

        // Not reached on cancellation, so that StopAsync counts this item as lost.
        _inFlight = 0;
    }

    internal async Task BackOffAsync(Exception exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        LogWorkerFailed(_logger, exception, typeof(TItem));

        // Never throw from here: cancellation ends the worker loop by its condition.
        _ = await Task.WhenAny(Task.Delay(TimeSpan.FromSeconds(1), _timeProvider, cancellationToken))
            .ConfigureAwait(false);
    }

    // The number of pending items, including delayed ones. Called while the queue is locked.
    protected virtual int PendingCount => _ready.Count + _delayed.Count;

    // Whether an item can be taken right away. Called while the queue is locked.
    protected virtual bool HasEligible => _ready.Count > 0;

    // Called while the queue is locked.
    protected void AddDelayed(QueuedItem<TItem> entry)
    {
        _ = _delayed.Add(entry);
        _ = _delayedBySequence?.Add(entry);
    }

    private void RemoveDelayed(QueuedItem<TItem> entry)
    {
        _ = _delayed.Remove(entry);
        _ = _delayedBySequence?.Remove(entry);
    }

    // Called while the queue is locked.
    protected virtual void Add(TItem item, DateTimeOffset due, DateTimeOffset now, string? key)
    {
        var entry = new QueuedItem<TItem>(item, due > now ? due : now, _sequence++, key);

        if (due > now)
        {
            AddDelayed(entry);
        }
        else
        {
            _ = _ready.Add(entry);
        }

        Reserve(key);
        Signal();
    }

    // Discards the pending item that was enqueued first. Called while the queue is locked.
    protected virtual void DropOldest() => Drop(Oldest()!);

    // Only for a queue that drops the oldest item.
    protected QueuedItem<TItem>? Oldest()
    {
        var oldest = _ready.Min;
        var oldestDelayed = _delayedBySequence!.Min;

        return oldest is null || (oldestDelayed is not null && oldestDelayed.Sequence < oldest.Sequence)
            ? oldestDelayed
            : oldest;
    }

    protected void Drop(QueuedItem<TItem> victim)
    {
        if (!_ready.Remove(victim))
        {
            RemoveDelayed(victim);
        }

        Dropped(victim.Key);
    }

    protected void Dropped(string? key)
    {
        Release(key);
        LogDropped(_logger, typeof(TItem));
    }

    protected void Reserve(string? key)
    {
        if (key is not null)
        {
            _ = _keys.Add(key);
        }
    }

    protected void Release(string? key)
    {
        if (key is not null)
        {
            _ = _keys.Remove(key);
        }
    }

    protected void Promote(DateTimeOffset now)
    {
        while (_delayed.Count > 0 && _delayed.Min!.DueAt <= now)
        {
            var entry = _delayed.Min;
            RemoveDelayed(entry);
            _ = _ready.Add(entry);
        }
    }

    protected void Signal()
    {
        var changed = _changed;
        _changed = null;
        changed?.SetResult();
    }

    // The signal of the next change. Called while the queue is locked, so that no change gets lost.
    private TaskCompletionSource NextChange() =>
        _changed ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    protected internal static void Validate(QueueEnqueueOptions? options)
    {
        if (options is { Delay: not null, DueAt: not null })
        {
            throw new ArgumentException("Set either a delay or a due time, not both.", nameof(options));
        }

        if (options?.Delay is { } delay)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, nameof(options));
        }
    }

    protected void ThrowIfStopping()
    {
        if (_stopping)
        {
            throw Stopping();
        }
    }

    protected static InvalidOperationException Stopping() => new($"The queue of '{typeof(TItem)}' is shutting down.");

    // Limits a duration to what a single timer accepts. Timers only know whole milliseconds and truncate: rounding
    // up keeps them from ending too early, and a fraction of a millisecond from becoming a busy wait.
    protected internal static TimeSpan Cap(TimeSpan duration) =>
        TimeSpan.FromMilliseconds(
            Math.Ceiling(TimeSpan.FromTicks(Math.Clamp(duration.Ticks, 0, MaxTimer.Ticks)).TotalMilliseconds)
        );

    [LoggerMessage(Level = LogLevel.Error, Message = "The processor of the queue of {ItemType} failed.")]
    private static partial void LogWorkerFailed(ILogger logger, Exception exception, Type itemType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The queue of {ItemType} is full, dropped the oldest item.")]
    private static partial void LogDropped(ILogger logger, Type itemType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discarded {Count} item(s) of the queue of {ItemType}.")]
    private static partial void LogDiscarded(ILogger logger, int count, Type itemType);
}
