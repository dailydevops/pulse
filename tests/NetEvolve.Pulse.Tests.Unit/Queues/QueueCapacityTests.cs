namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Bounded queues and their full modes.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueCapacityTests
{
    [Test]
    public async Task Capacity_IsUnboundedByDefault(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        for (var i = 0; i < 10_000; i++)
        {
            var accepted = host.Queue.EnqueueAsync(new Job(i), cancellationToken: cancellationToken);
            _ = await Assert.That(accepted.IsCompletedSuccessfully).IsTrue();
        }
    }

    [Test]
    public async Task Full_WithReject_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 1;
                o.FullMode = QueueFullMode.Reject;
            })
        );
        await host.EnqueueAsync([1], cancellationToken);

        _ = await Assert.ThrowsAsync<QueueFullException>(() =>
            host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken)
        );
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_DelayedItemsCountTowardsTheCapacity(bool sorted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 1;
                o.FullMode = QueueFullMode.Reject;
            })
        );
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);

        _ = await Assert.ThrowsAsync<QueueFullException>(() =>
            host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken)
        );
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_DuplicateIsIgnoredInsteadOfRejected(bool sorted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 1;
                o.FullMode = QueueFullMode.Reject;
                o.DeduplicationKey = _ => "same";
            })
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_WithDropOldest_DiscardsOldestItemAndFreesItsKey(
        bool sorted,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
                o.DeduplicationKey = j => $"{j.Id}";
            })
        );
        await host.EnqueueAsync([1, 2, 3], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.EnqueueAsync([1], cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,3,1");
        _ = await Assert
            .That(host.Log.Messages)
            .Contains($"The queue of {typeof(Job)} is full, dropped the oldest item.");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_WithDropOldest_DropsADelayedItemIfItIsTheOldest(
        bool sorted,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([2, 3], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,3");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_WithDropOldest_KeepsADelayedItemThatIsNewerThanTheReadyOne(
        bool sorted,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        await host.EnqueueAsync([1], cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([3], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,3");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_WithDropOldest_DropsTheOldestOfOnlyDelayedItems(
        bool sorted,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(20), cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueDelayedAsync(3, TimeSpan.FromSeconds(10), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(20));
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,3");
    }

    [Test]
    public async Task Full_WithDropOldest_KeepsTheOldItemIfTheNewOneIsInvalid(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 1;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        await host.EnqueueAsync([1], cancellationToken);

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            host.EnqueueDelayedAsync(2, TimeSpan.MaxValue, cancellationToken)
        );
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_WithWait_BlocksProducerUntilThereIsRoom(bool sorted, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 1;
                Order(o, sorted);
            })
        );
        await host.EnqueueAsync([1], cancellationToken);

        var blocked = host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken);
        _ = await Assert.That(blocked.IsCompleted).IsFalse();

        await host.StartAsync(cancellationToken);
        await blocked;
        await host.Recorder.WaitForAsync(2, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Full_WithWait_ProducersWithTheSameKeyEnqueueOnce(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 1;
                o.DeduplicationKey = j => j.Id == 1 ? "a" : "b";
            })
        );
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, token) => gate.WaitAsync(token);
        await host.EnqueueAsync([1], cancellationToken);
        var first = host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken);
        var second = host.Queue.EnqueueAsync(new Job(3), cancellationToken: cancellationToken);

        // The consumer keeps item 1, so whichever producer gets in stays pending and blocks the key.
        await host.StartAsync(cancellationToken);
        await Task.WhenAll(first, second);
        _ = gate.Release(2);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.StopAsync(cancellationToken);

        // Only one of the two waiting items got in; which one is not defined.
        _ = await Assert.That(host.Recorder.Entries.Count).IsEqualTo(2);
    }

    [Test]
    public async Task Full_WithWait_CanBeCanceled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.Capacity = 1));
        await host.EnqueueAsync([1], cancellationToken);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var blocked = host.Queue.EnqueueAsync(new Job(2), cancellationToken: cts.Token);
        await cts.CancelAsync();

        _ = await Assert.That(blocked).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task Full_WithDropOldest_DropsTheOldestBehindAPendingWakeUp(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        // The delayed item leaves a wake-up in front of item 2 in the channel.
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([2], cancellationToken);
        await host.EnqueueDelayedAsync(3, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([4], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,4");
    }

    [Test]
    public async Task QueueFullException_ProvidesTheStandardConstructors(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var cause = new TimeoutException();

        _ = await Assert.That(new QueueFullException().Message).IsEqualTo("The queue is full.");
        _ = await Assert.That(new QueueFullException("custom").Message).IsEqualTo("custom");
        var wrapped = new QueueFullException("custom", cause);
        _ = await Assert.That(wrapped.InnerException).IsSameReferenceAs(cause);
        _ = await Assert.That(wrapped).IsAssignableTo<InvalidOperationException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Full_WithDropOldest_ForgetsADelayedItemThatWasConsumed(
        bool sorted,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                Order(o, sorted);
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        // A consumed item that were still taken for the oldest one would keep item 2 from being dropped.
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueDelayedAsync(3, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueDelayedAsync(4, TimeSpan.FromSeconds(10), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.Recorder.WaitForAsync(3, cancellationToken);
        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,3,4");
    }

    private static void Order(QueueOptions<Job> options, bool sorted)
    {
        if (sorted)
        {
            _ = options.UseProcessor<OldestFirstProcessor>();
        }
    }
}
