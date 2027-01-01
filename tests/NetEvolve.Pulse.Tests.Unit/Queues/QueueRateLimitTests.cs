namespace NetEvolve.Pulse.Tests.Unit.Queues;

using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// The rate limit of in-process queues.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueRateLimitTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    [Test]
    [Arguments(0, 1)]
    [Arguments(-1, 1)]
    [Arguments(1, 0)]
    [Arguments(1, -1)]
    public async Task UseRateLimit_WithInvalidArguments_Throws(int permits, int seconds)
    {
        var options = new QueueOptions<Job>();

        _ = await Assert
            .That(() => options.UseRateLimit(permits, TimeSpan.FromSeconds(seconds)))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task UseRateLimit_WithABroker_FailsAtRegistration()
    {
        using var broker = new FakeBroker();

        _ = await Assert
            .That(() =>
                TestHost.Create(c =>
                    c.AddQueue<Job, Consumer>(o => o.UseRateLimit(1, Interval).UseBroker(new FakeBrokerOptions(broker)))
                )
            )
            .Throws<NotSupportedException>()
            .WithMessage(
                $"The broker queue of '{typeof(Job)}' does not support UseRateLimit.",
                StringComparison.Ordinal
            );
    }

    [Test]
    public async Task Items_AreSpacedEvenly_AlsoAfterAnIdleTime(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Ten per 100 seconds is one every ten seconds, not ten at once.
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.UseRateLimit(10, TimeSpan.FromSeconds(100)))
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await AssertStartsAfterAsync(host, total: 2, expected: "1,2", cancellationToken);

        // Unused slots do not add up to a burst. The clock must not move before the worker waits for the next slot.
        _ = await host.Time.WaitForArmedAsync(Interval, 2, cancellationToken);
        host.Time.Advance(TimeSpan.FromHours(1));
        await host.EnqueueAsync([3, 4], cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);
        await AssertStartsAfterAsync(host, total: 4, expected: "1,2,3,4", cancellationToken);
    }

    [Test]
    public async Task Items_WithAnIntervalOfAFractionOfAMillisecond_AreNotStartedEarly(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.UseRateLimit(3, TimeSpan.FromSeconds(1)))
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromMilliseconds(334), cancellationToken);
        host.Time.Advance(TimeSpan.FromMilliseconds(333));
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        host.Time.Advance(Tick);
        await host.Recorder.WaitForAsync(2, cancellationToken);
    }

    [Test]
    public async Task Wait_DoesNotShrinkWhileTheWallClockMoves(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseRateLimit(1, Interval)));
        // Every reading of the wall clock is later than the one before. A timer that is shorter than the rest of
        // the interval is truncated to whole milliseconds and ends too early, down to a busy wait.
        host.Time.AutoAdvanceAmount = TimeSpan.FromMicroseconds(100);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        // Waits for whatever is armed first, also a shortened delay.
        var delay = await host.Time.WaitForArmedAsync(Timeout.InfiniteTimeSpan, 0, cancellationToken);

        _ = await Assert.That(delay).IsEqualTo(Interval);
    }

    [Test]
    public async Task Lifo_ChoosesTheItemWhenTheSlotIsFree(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.UseLifo().UseRateLimit(1, Interval))
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        _ = await host.Time.WaitForArmedAsync(Interval, 1, cancellationToken);
        await host.EnqueueAsync([3], cancellationToken);
        // The clock must not move before the woken worker has armed its timer again.
        _ = await host.Time.WaitForArmedAsync(Interval, 2, cancellationToken);

        host.Time.Advance(Interval);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,3");
    }

    [Test]
    public async Task Retries_DoNotCount(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseRateLimit(1, Interval)));
        var failed = false;
        host.Recorder.OnConsume = (_, _) =>
        {
            if (failed)
            {
                return Task.CompletedTask;
            }

            failed = true;
            throw new InvalidOperationException("boom");
        };
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        // The retry comes after its own delay of one second, not after the interval.
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(2, cancellationToken);

        // The next item is one interval after the first attempt, not after the retry.
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(9), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(9));
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1,2");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Shutdown_KeepsTheLimitWhileDraining(bool lifo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = CreateDraining(lifo);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        _ = await host.Time.WaitForArmedAsync(Interval, 1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromMinutes(1), cancellationToken);
        // The stop wakes the worker; the clock must not move before it has armed its timer again.
        _ = await host.Time.WaitForArmedAsync(Interval, 2, cancellationToken);
        host.Time.Advance(Interval - Tick);
        _ = await Assert.That(stop.IsCompleted).IsFalse();
        _ = await Assert.That(host.Recorder.Entries.Count).IsEqualTo(1);
        host.Time.Advance(Tick);
        await stop.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        _ = await Assert.That(host.Recorder.Entries.Count).IsEqualTo(2);
        _ = await Assert
            .That(host.Log.Messages.Where(x => x.StartsWith("Discarded", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task Shutdown_DrainsADelayedItemThatBecameDue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = CreateDraining(lifo: false);
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, token) => gate.WaitAsync(token);
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));

        var stop = host.StopAsync(cancellationToken);
        // The worker asks for the next slot only now, while the queue is stopping.
        _ = gate.Release(2);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(9), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(9));
        await stop.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Shutdown_AfterDrainTimeout_DiscardsTheWaitingItemsAndLogs(
        bool lifo,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => Configure(o, lifo).UseRateLimit(1, TimeSpan.FromMinutes(1)))
        );
        await host.EnqueueAsync([1, 2, 3], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await stop;

        _ = await Assert.That(host.Recorder.Entries.Count).IsEqualTo(1);
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 2 item(s) of the queue of {typeof(Job)}.");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Shutdown_WithNothingLeft_DoesNotWaitForTheSlot(bool lifo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = CreateDraining(lifo);
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(Interval, cancellationToken);
        // Leaves only the wake-up of a delayed item behind, which is discarded.
        await host.EnqueueDelayedAsync(2, TimeSpan.FromHours(1), cancellationToken);

        // The clock does not move.
        await host.StopAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
    }

    private static TestHost CreateDraining(bool lifo) =>
        TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.ShutdownDrainTimeout = TimeSpan.FromMinutes(1);
                _ = Configure(o, lifo).UseRateLimit(1, Interval);
            })
        );

    private static QueueOptions<Job> Configure(QueueOptions<Job> options, bool lifo) =>
        lifo ? options.UseLifo() : options;

    // The next item starts exactly one interval of ten seconds after the previous one.
    private static async Task AssertStartsAfterAsync(
        TestHost host,
        int total,
        string expected,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await host.Time.WaitForTimerAsync(Interval, cancellationToken);
        host.Time.Advance(Interval - Tick);
        _ = await Assert.That(host.Recorder.Entries.Count).IsEqualTo(total - 1);
        host.Time.Advance(Tick);
        await host.Recorder.WaitForAsync(total, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo(expected);
    }
}
