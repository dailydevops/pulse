namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// FIFO queues have a channel based store; it has to behave like the sorted store of the other orders.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueStoreTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Delayed_ByAFractionOfAMillisecond_ArmsAWholeMillisecond(
        bool lifo,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => _ = lifo ? o.UseLifo() : o));
        await host.EnqueueDelayedAsync(1, TimeSpan.FromMicroseconds(500), cancellationToken);
        await host.StartAsync(cancellationToken);

        // The clock must not move before the worker has armed its timer. Timers truncate to whole milliseconds,
        // so a shorter one ends right away and the worker spins.
        var armed = await host.Time.WaitForArmedAsync(Timeout.InfiniteTimeSpan, 0, cancellationToken);
        _ = await Assert.That(armed).IsEqualTo(TimeSpan.FromMilliseconds(1));

        host.Time.Advance(armed);
        await host.Recorder.WaitForAsync(1, cancellationToken);
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task FifoConfigurations_UseTheChannelStore(int variant, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            _ = c.AddQueue<Job, Consumer>(o =>
                _ = variant switch
                {
                    0 => o,
                    1 => o.UseLifo().UseFifo(),
                    2 => o.UseProcessor<FifoQueueProcessor<Job>>(),
                    3 => Bounded(o),
                    _ => Deduplicated(o),
                }
            )
        );

        _ = await Assert.That(host.Queue).IsTypeOf<ChannelQueue<Job>>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task OtherOrders_UseTheSortedStore(bool custom, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => _ = custom ? o.UseProcessor<OldestFirstProcessor>() : o.UseLifo())
        );

        _ = await Assert.That(host.Queue.GetType()).IsEqualTo(typeof(InMemoryQueue<Job>));
    }

    [Test]
    [Arguments(StoreKind.Channel)]
    [Arguments(StoreKind.TrackedChannel)]
    [Arguments(StoreKind.Sorted)]
    public async Task EveryStore_KeepsTheEnqueueOrderAcrossDelayedItems(
        StoreKind store,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(store);
        await host.EnqueueAsync([1], cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([3], cancellationToken);
        await host.Queue.EnqueueAsync(
            new Job(4),
            new QueueEnqueueOptions { DueAt = host.Time.GetUtcNow().AddSeconds(20) },
            cancellationToken
        );
        await host.EnqueueAsync([5], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(4, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(10), cancellationToken);

        // An immediate item wakes the consumer although it waits for a timer.
        await host.EnqueueAsync([6], cancellationToken);
        await host.Recorder.WaitForAsync(5, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(10), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.Recorder.WaitForAsync(6, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2,3,5,6,4");
    }

    [Test]
    [Arguments(StoreKind.Channel)]
    [Arguments(StoreKind.TrackedChannel)]
    [Arguments(StoreKind.Sorted)]
    public async Task EveryStore_CountsPendingAndDueItemsAsDiscarded(
        StoreKind store,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(store);
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(1), cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromHours(1), cancellationToken);
        await host.EnqueueAsync([3], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 3 item(s) of the queue of {typeof(Job)}.");
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.EnqueueDelayedAsync(4, TimeSpan.FromSeconds(1), cancellationToken)
        );
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Queue.EnqueueAsync(new Job(5), cancellationToken: cancellationToken)
        );
    }

    [Test]
    [Arguments(StoreKind.Channel)]
    [Arguments(StoreKind.TrackedChannel)]
    [Arguments(StoreKind.Sorted)]
    public async Task EveryStore_ConsumesEveryItemOfConcurrentProducersInTheirOrder(
        StoreKind store,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(store);
        await host.StartAsync(cancellationToken);

        await Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(producer =>
                    Task.Run(
                        async () =>
                        {
                            for (var i = 0; i < 250; i++)
                            {
                                await host.Queue.EnqueueAsync(
                                    new Job((producer * 1000) + i),
                                    cancellationToken: cancellationToken
                                );
                            }
                        },
                        cancellationToken
                    )
                )
        );
        await host.Recorder.WaitForAsync(1000, cancellationToken);

        var consumed = host.Recorder.Entries.Select(int.Parse).ToList();
        _ = await Assert.That(consumed.Distinct().Count()).IsEqualTo(1000);
        foreach (var producer in consumed.GroupBy(x => x / 1000))
        {
            _ = await Assert.That(producer.SequenceEqual(producer.Order())).IsTrue();
        }
    }

    [Test]
    [Arguments(StoreKind.Channel)]
    [Arguments(StoreKind.TrackedChannel)]
    [Arguments(StoreKind.Sorted)]
    public async Task EveryStore_DrainsEligibleItemsAndStops(StoreKind store, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(store);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
        _ = await Assert.That(host.Log.Messages).IsEmpty();
    }

    private static QueueOptions<Job> Bounded(QueueOptions<Job> options)
    {
        options.Capacity = int.MaxValue;
        return options;
    }

    private static QueueOptions<Job> Deduplicated(QueueOptions<Job> options)
    {
        options.DeduplicationKey = job => $"{job.Id}";
        return options;
    }

    private static TestHost Create(StoreKind store) =>
        TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
                _ = store switch
                {
                    StoreKind.Channel => o,
                    StoreKind.TrackedChannel => Deduplicated(Bounded(o)),
                    _ => o.UseProcessor<OldestFirstProcessor>(),
                }
            )
        );

    public enum StoreKind
    {
        Channel,
        TrackedChannel,
        Sorted,
    }
}
