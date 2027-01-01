namespace NetEvolve.Pulse.Queues;

using System.Threading.Channels;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// The store of a FIFO queue: eligible items pass through a <see cref="Channel{T}"/>. A channel cannot order by
/// due time, so delayed items wait in the sorted sets of the base class and are merged by the order of enqueuing
/// once due. Without capacity and deduplication immediate items need neither a lock nor an allocation per item.
/// </summary>
internal sealed class ChannelQueue<TItem> : InMemoryQueue<TItem>
{
    // Not restricted to a single reader, because only then the channel supports peeking.
    private readonly Channel<Envelope> _channel = Channel.CreateUnbounded<Envelope>();

    // Capacity and deduplication need bookkeeping: every change then happens under the lock.
    private readonly bool _tracked;
    private int _pending;

    public ChannelQueue(
        IServiceProvider services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, TItem, CancellationToken, Task> consume
    )
        : base(services, options, consume) =>
        _tracked = options.Capacity is not null || options.DeduplicationKey is not null;

    /// <inheritdoc />
    public override async Task EnqueueAsync(
        TItem item,
        QueueEnqueueOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();

        if (_tracked)
        {
            await base.EnqueueAsync(item, options, cancellationToken).ConfigureAwait(false);
            return;
        }

        Validate(options);

        if (options is null || !TryDelay(item, options))
        {
            // The channel is completed when the queue stops, so writing is the check for that. The stop flag
            // of the base class is set a moment later and must not be asked here, or the item would get lost.
            Write(new Envelope(item, Interlocked.Increment(ref _sequence), Key: null));
        }
    }

    protected override int PendingCount => _pending;

    protected override bool HasEligible
    {
        get
        {
            _ = SkipWakeUps();

            return base.HasEligible || _channel.Reader.TryPeek(out _);
        }
    }

    protected override void Add(TItem item, DateTimeOffset due, DateTimeOffset now, string? key)
    {
        var sequence = Interlocked.Increment(ref _sequence);

        if (due > now)
        {
            _ = _delayed.Add(new QueuedItem<TItem>(item, due, sequence, key));
            // Lets the sleeping worker rearm its timer.
            _ = _channel.Writer.TryWrite(Envelope.WakeUp);
        }
        else
        {
            Write(new Envelope(item, sequence, key));
        }

        Reserve(key);
        _pending++;
    }

    protected override void DropOldest()
    {
        var sorted = Oldest();
        var woken = SkipWakeUps();

        if (_channel.Reader.TryPeek(out var head) && (sorted is null || head.Sequence < sorted.Sequence))
        {
            _ = _channel.Reader.TryRead(out _);
            Dropped(head.Key);
        }
        else
        {
            Drop(sorted!);
        }

        // The worker may not have seen the wake-up yet.
        if (woken)
        {
            _ = _channel.Writer.TryWrite(Envelope.WakeUp);
        }

        _pending--;
    }

    internal override async ValueTask<(bool Found, TItem Item)> NextAsync(
        QueueProcessor<TItem> processor,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            DateTimeOffset? wake;

            // Only the worker and producers that need bookkeeping or a delay take this lock.
            lock (_lock)
            {
                Promote(_timeProvider.GetUtcNow());
                var late = _ready.Min;
                _ = SkipWakeUps();

                if (_channel.Reader.TryPeek(out var head) && (late is null || head.Sequence < late.Sequence))
                {
                    _ = _channel.Reader.TryRead(out _);
                    return Take(head.Item!, head.Key);
                }

                if (late is not null)
                {
                    _ = _ready.Remove(late);
                    return Take(late.Item, late.Key);
                }

                if (_stopping)
                {
                    return (false, default!);
                }

                wake = _delayed.Count > 0 ? _delayed.Min!.DueAt : null;
            }

            await WaitAsync(wake, cancellationToken).ConfigureAwait(false);
        }
    }

    protected override int CloseIntake()
    {
        // Locked, so that the channel cannot be completed in the middle of a producer's bookkeeping.
        lock (_lock)
        {
            _ = _channel.Writer.TryComplete();

            return base.CloseIntake();
        }
    }

    protected override int ClearPending()
    {
        var pending = base.ClearPending();

        while (_channel.Reader.TryRead(out var envelope))
        {
            pending += envelope.IsWakeUp ? 0 : 1;
        }

        return pending;
    }

    // Called while the queue is locked.
    private (bool Found, TItem Item) Take(TItem item, string? key)
    {
        _inFlight = 1;

        if (_tracked)
        {
            Release(key);
            _pending--;
            // Releases producers that wait for room.
            Signal();
        }

        return (true, item);
    }

    // Removes the wake-ups in front of the oldest item of the channel; true if there were any.
    private bool SkipWakeUps()
    {
        var skipped = false;

        while (_channel.Reader.TryPeek(out var head) && head.IsWakeUp)
        {
            skipped = _channel.Reader.TryRead(out _);
        }

        return skipped;
    }

    private void Write(Envelope envelope)
    {
        if (!_channel.Writer.TryWrite(envelope))
        {
            throw Stopping();
        }
    }

    // Stores the item with the delayed ones if it is not yet due.
    private bool TryDelay(TItem item, QueueEnqueueOptions options)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            var due = options.Delay is { } delay ? now + delay : options.DueAt ?? now;
            if (due <= now)
            {
                return false;
            }

            ThrowIfStopping();
            Add(item, due, now, key: null);

            return true;
        }
    }

    private async Task WaitAsync(DateTimeOffset? wake, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (wake is not { } until)
        {
            _ = await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        // Canceling releases whichever of the two did not complete.
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var written = _channel.Reader.WaitToReadAsync(either.Token).AsTask();
        var timer = Task.Delay(Cap(until - _timeProvider.GetUtcNow()), _timeProvider, either.Token);
        _ = await Task.WhenAny(written, timer).ConfigureAwait(false);
        await either.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    // The sequence of items starts at one; zero marks a wake-up.
    private readonly record struct Envelope(TItem? Item, long Sequence, string? Key)
    {
        public static Envelope WakeUp => default;

        public bool IsWakeUp => Sequence == 0;
    }
}
