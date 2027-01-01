namespace NetEvolve.Pulse.Tests.Unit.Queues;

using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

/// <summary>
/// A fake clock that tells when the queue has armed a timer, so that tests never have to wait in real time.
/// </summary>
internal sealed class ObservableTimeProvider : FakeTimeProvider, IDisposable
{
    private readonly ConcurrentDictionary<ITimer, DateTimeOffset> _due = new();
    private readonly SemaphoreSlim _changed = new(0);
    private readonly ConcurrentQueue<TimeSpan> _armed = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ObservedTimer(this, base.CreateTimer(callback, state, dueTime, period));
        Track(timer, dueTime);
        return timer;
    }

    /// <summary>
    /// Waits until finite timers with exactly this delay were armed <paramref name="count"/> times and returns the
    /// delay of the first finite timer. With a count of zero any finite timer will do. Tells a timer that was armed again apart from the one it replaces.
    /// </summary>
    public async Task<TimeSpan> WaitForArmedAsync(TimeSpan delay, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (count == 0 ? _armed.IsEmpty : _armed.Count(x => x == delay) < count)
        {
            if (!await _changed.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
            {
                throw new TimeoutException($"No {count}. timer of {delay} was armed, got {string.Join(", ", _armed)}.");
            }
        }

        _ = _armed.TryPeek(out var first);

        return first;
    }

    public async Task WaitForTimerAsync(TimeSpan dueIn, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var due = GetUtcNow() + dueIn;
        while (!_due.Values.Contains(due))
        {
            if (!await _changed.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
            {
                throw new TimeoutException($"No timer due in {dueIn} was armed.");
            }
        }
    }

    public void Dispose() => _changed.Dispose();

    private void Track(ITimer timer, TimeSpan dueTime)
    {
        if (dueTime == Timeout.InfiniteTimeSpan)
        {
            _ = _due.TryRemove(timer, out _);
            return;
        }

        _armed.Enqueue(dueTime);
        _due[timer] = GetUtcNow() + dueTime;
        _ = _changed.Release();
    }

    private sealed class ObservedTimer(ObservableTimeProvider owner, ITimer inner) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            var changed = inner.Change(dueTime, period);
            owner.Track(this, dueTime);
            return changed;
        }

        public void Dispose()
        {
            _ = owner._due.TryRemove(this, out _);
            inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            _ = owner._due.TryRemove(this, out _);
            return inner.DisposeAsync();
        }
    }
}
