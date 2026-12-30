namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Ordering, delays and deduplication of in-process queues.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueTests
{
    [Test]
    public async Task Fifo_ProcessesItemsInArrivalOrder(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueAsync([1, 2, 3], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Lifo_ProcessesNewestItemsFirst(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseLifo()));
        await host.EnqueueAsync([1, 2, 3], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2,1");
    }

    [Test]
    public async Task UseFifo_ReplacesAnEarlierChoice(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseLifo().UseFifo()));
        await host.EnqueueAsync([1, 2], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Delayed_ItemsBecomeEligibleAtDueTime(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.StartAsync(cancellationToken);

        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.Queue.EnqueueAsync(
            new Job(2),
            new QueueEnqueueOptions { DueAt = host.Time.GetUtcNow().AddSeconds(5) },
            cancellationToken
        );
        await host.Queue.EnqueueAsync(
            new Job(3),
            new QueueEnqueueOptions { DueAt = host.Time.GetUtcNow().AddSeconds(-5) },
            cancellationToken
        );
        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(4));
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3");

        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(2, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2");

        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await host.Recorder.WaitForAsync(3, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2,1");
    }

    [Test]
    public async Task Delayed_DueItem_KeepsItsEnqueuePosition(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([2], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Delayed_DueItem_IsTakenByItsEnqueuePositionWithLifo(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseLifo()));
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([2], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,1");
    }

    [Test]
    public async Task Delayed_BeyondTheLongestTimer_IsStillProcessed(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueDelayedAsync(1, TimeSpan.FromDays(100), cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromDays(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromDays(100));
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
    }

    [Test]
    public async Task Delayed_WithInvalidOptions_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(-1), cancellationToken)
        );
        _ = await Assert.ThrowsAsync<ArgumentException>(() =>
            host.Queue.EnqueueAsync(
                new Job(1),
                new QueueEnqueueOptions { Delay = TimeSpan.Zero, DueAt = DateTimeOffset.UnixEpoch },
                cancellationToken
            )
        );
    }

    [Test]
    public async Task Enqueue_WithNullItem_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            host.Queue.EnqueueAsync(null!, cancellationToken: cancellationToken)
        );
    }

    [Test]
    public async Task Enqueue_WithCanceledToken_DoesNotAcceptItem(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            host.Queue.EnqueueAsync(new Job(1), cancellationToken: new CancellationToken(true))
        );
        await host.EnqueueAsync([2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2");
    }

    [Test]
    public async Task Deduplication_CollapsesPendingItemsWithSameKey(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = j => $"{j.Id % 2}")
        );
        await host.EnqueueAsync([1, 2, 3, 4], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.EnqueueAsync([5], cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2,5");
    }

    [Test]
    public async Task Deduplication_KeyIsFreeOnceTheConsumerTookTheItem(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = _ => "same"));
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, token) => gate.WaitAsync(token);
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        // Item 1 is being consumed, so its key no longer blocks.
        await host.EnqueueAsync([2, 3], cancellationToken);
        _ = gate.Release(2);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Deduplication_DelayedPendingItemBlocksItsKey(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = _ => "same"));
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([2], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(10), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
    }

    [Test]
    public async Task Deduplication_KeysAreComparedOrdinally(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = j => j.Id == 1 ? "a" : "A")
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Deduplication_FailingKeySelector_ThrowsAndEnqueuesNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = j => j.Id == 1 ? throw new FormatException() : "k")
        );

        _ = await Assert.ThrowsAsync<FormatException>(() =>
            host.Queue.EnqueueAsync(new Job(1), cancellationToken: cancellationToken)
        );
        await host.EnqueueAsync([2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2");
    }
}
