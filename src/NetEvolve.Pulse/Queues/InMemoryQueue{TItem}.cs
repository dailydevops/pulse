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
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    // Upper bound of one timer; Task.Delay rejects very long delays.
    private static readonly TimeSpan MaxTimer = TimeSpan.FromDays(1);

    private readonly QueueOptions<TItem> _options;
    private readonly Func<IServiceProvider, TItem, CancellationToken, Task> _consume;
    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopeFactory;
    protected readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

#if NET9_0_OR_GREATER
    protected readonly Lock _lock = new();
#else
    protected readonly object _lock = new();
#endif

    protected readonly SortedSet<QueuedItem<TItem>> _ready = new(
        Comparer<QueuedItem<TItem>>.Create(static (x, y) => x.Sequence.CompareTo(y.Sequence))
    );
    protected readonly SortedSet<QueuedItem<TItem>> _delayed = new(
        Comparer<QueuedItem<TItem>>.Create(
            static (x, y) => x.DueAt == y.DueAt ? x.Sequence.CompareTo(y.Sequence) : x.DueAt.CompareTo(y.DueAt)
        )
    );
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _abort = new();

    private TaskCompletionSource _changed = NewSignal();
    protected long _sequence;
    protected int _inFlight;
    protected bool _stopping;
    private bool _disposed;
    private Task? _worker;

    public InMemoryQueue(
        IServiceProvider services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, TItem, CancellationToken, Task> consume
    )
    {
        _services = services;
        _options = options;
        _consume = consume;
        _scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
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

                changed = _changed.Task;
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

            DateTimeOffset? wake;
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

                wake = _delayed.Count > 0 ? _delayed.Min!.DueAt : null;
                changed = _changed;
            }

            await WaitAsync(changed, wake, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitAsync(
        TaskCompletionSource changed,
        DateTimeOffset? wake,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The time may already have passed; the timer then completes right away.
        var delay = wake is { } until ? Cap(until - _timeProvider.GetUtcNow()) : Timeout.InfiniteTimeSpan;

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

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await AttemptAsync(item, cancellationToken).ConfigureAwait(false);
                break;
            }
#pragma warning disable CA1031 // Any consumer failure is retried or reported.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                if (attempt >= _options.MaxRetryCount)
                {
                    await ReportAsync(item, ex, cancellationToken).ConfigureAwait(false);
                    break;
                }

                LogRetry(_logger, ex, typeof(TItem), attempt + 1, _options.MaxRetryCount);

                var factor = Math.Pow(2, attempt);
                var delay = TimeSpan.FromTicks(
                    (long)Math.Min(_options.RetryBaseDelay.Ticks * factor, MaxRetryDelay.Ticks)
                );
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }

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

    private async Task AttemptAsync(TItem item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scope = _scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;
            Func<TItem, CancellationToken, Task> pipeline = (current, token) => _consume(provider, current, token);

            // Wrap from last to first, so that the first registered interceptor is the outermost one.
            foreach (var interceptor in provider.GetServices<IQueueInterceptor<TItem>>().Reverse())
            {
                var next = pipeline;
                pipeline = (current, token) => interceptor.HandleAsync(current, next, token);
            }

            await pipeline(item, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ReportAsync(TItem item, Exception exception, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        LogFailed(_logger, exception, typeof(TItem));

        if (_options.OnFailed is not { } onFailed)
        {
            return;
        }

        try
        {
            var scope = _scopeFactory.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await onFailed(scope.ServiceProvider, item, exception, cancellationToken).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A faulty callback must not stop the queue.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogCallbackFailed(_logger, ex, typeof(TItem));
        }
    }

    // The number of pending items, including delayed ones. Called while the queue is locked.
    protected virtual int PendingCount => _ready.Count + _delayed.Count;

    // Called while the queue is locked.
    protected virtual void Add(TItem item, DateTimeOffset due, DateTimeOffset now, string? key)
    {
        var entry = new QueuedItem<TItem>(item, due > now ? due : now, _sequence++, key);

        _ = (due > now ? _delayed : _ready).Add(entry);
        Reserve(key);
        Signal();
    }

    // Discards the pending item that was enqueued first. Called while the queue is locked.
    protected virtual void DropOldest() => Drop(Oldest()!);

    // ponytail: linear scan of the delayed items; keep a third set by sequence if that shows up in profiles.
    protected QueuedItem<TItem>? Oldest()
    {
        var oldest = _ready.Min;
        var oldestDelayed = _delayed.MinBy(x => x.Sequence);

        return oldest is null || (oldestDelayed is not null && oldestDelayed.Sequence < oldest.Sequence)
            ? oldestDelayed
            : oldest;
    }

    protected void Drop(QueuedItem<TItem> victim)
    {
        _ = _ready.Remove(victim) || _delayed.Remove(victim);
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
            _ = _delayed.Remove(entry);
            _ = _ready.Add(entry);
        }
    }

    protected void Signal()
    {
        var changed = _changed;
        _changed = NewSignal();
        changed.SetResult();
    }

    protected static void Validate(QueueEnqueueOptions? options)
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

    // Limits a duration to what a single timer accepts.
    protected static TimeSpan Cap(TimeSpan duration) =>
        TimeSpan.FromTicks(Math.Clamp(duration.Ticks, 0, MaxTimer.Ticks));

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Attempt for a queue of {ItemType} failed, retry {Retry} of {MaxRetryCount}."
    )]
    private static partial void LogRetry(
        ILogger logger,
        Exception exception,
        Type itemType,
        int retry,
        int maxRetryCount
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Giving up on an item of the queue of {ItemType}.")]
    private static partial void LogFailed(ILogger logger, Exception exception, Type itemType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The failure callback of the queue of {ItemType} failed.")]
    private static partial void LogCallbackFailed(ILogger logger, Exception exception, Type itemType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The processor of the queue of {ItemType} failed.")]
    private static partial void LogWorkerFailed(ILogger logger, Exception exception, Type itemType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The queue of {ItemType} is full, dropped the oldest item.")]
    private static partial void LogDropped(ILogger logger, Type itemType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Discarded {Count} item(s) of the queue of {ItemType}.")]
    private static partial void LogDiscarded(ILogger logger, int count, Type itemType);
}
