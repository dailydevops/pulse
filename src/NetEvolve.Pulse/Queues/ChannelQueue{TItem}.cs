namespace NetEvolve.Pulse.Queues;

using System.Threading.Channels;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// The store of a plain FIFO queue: immediate items pass through a <see cref="Channel{T}"/> without a lock or an
/// allocation per item. Delayed items wait in the sorted sets of the base class; once due, they are merged by the
/// order of enqueuing.
/// </summary>
internal sealed class ChannelQueue<TItem> : InMemoryQueue<TItem>
{
    // Not restricted to a single reader, because only then the channel supports peeking.
    private readonly Channel<Envelope> _channel = Channel.CreateUnbounded<Envelope>();

    public ChannelQueue(
        IServiceProvider services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, IReadOnlyList<TItem>, CancellationToken, Task> consume
    )
        : base(services, options, consume) { }

    /// <inheritdoc />
    // Async only so that failures are reported through the task, as by the base class; it never suspends.
    public override async Task EnqueueAsync(
        TItem item,
        QueueEnqueueOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        Validate(options);

        if (options is null || !TryDelay(item, options))
        {
            var envelope = new Envelope(item, Interlocked.Increment(ref _sequence), IsWakeUp: false);

            // The channel is completed when the queue stops, so writing is the check for that. The stop flag
            // of the base class is set a moment later and must not be asked here, or the item would get lost.
            if (!_channel.Writer.TryWrite(envelope))
            {
                throw Stopping();
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    internal override async ValueTask<IReadOnlyList<TItem>?> NextAsync(
        QueueProcessor<TItem> processor,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reader = _channel.Reader;

            QueuedItem<TItem>? late;
            DateTimeOffset? wake;
            bool closed;

            // Only the worker and delayed producers take this lock; immediate producers never do.
            lock (_lock)
            {
                closed = _stopping;
                Promote(_timeProvider.GetUtcNow());
                late = _ready.Min;
                wake = _delayed.Count > 0 ? _delayed.Min!.DueAt : null;
            }

            var found = reader.TryPeek(out var head);

            if (found && head.IsWakeUp)
            {
                _ = reader.TryRead(out _);
                continue;
            }

            if (found && (late is null || head.Sequence < late.Sequence))
            {
                // Fails only if a shutdown has discarded the items meanwhile.
                if (reader.TryRead(out head))
                {
                    _inFlight = 1;
                    return [head.Item!];
                }

                continue;
            }

            if (late is not null)
            {
                lock (_lock)
                {
                    _ = _ready.Remove(late);
                    _inFlight = 1;
                }

                return [late.Item];
            }

            if (closed)
            {
                return null;
            }

            await WaitAsync(wake, cancellationToken).ConfigureAwait(false);
        }
    }

    protected override int CloseIntake()
    {
        // Complete first: once the worker sees the queue closed, no item can arrive anymore.
        _ = _channel.Writer.TryComplete();

        return base.CloseIntake();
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
            _ = _delayed.Add(new QueuedItem<TItem>(item, due, Interlocked.Increment(ref _sequence), key: null));
        }

        // Lets the sleeping worker rearm its timer.
        _ = _channel.Writer.TryWrite(new Envelope(default, 0, IsWakeUp: true));

        return true;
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

    private readonly record struct Envelope(TItem? Item, long Sequence, bool IsWakeUp);
}
