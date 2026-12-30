namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// The plain FIFO queue has its own channel based store; it has to behave like the ordered store.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueStoreTests
{
    [Test]
    public async Task PlainFifo_UsesTheChannelStore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var byDefault = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await using var explicitFifo = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseLifo().UseFifo()));

        _ = await Assert.That(byDefault.Queue).IsTypeOf<ChannelQueue<Job>>();
        _ = await Assert.That(explicitFifo.Queue).IsTypeOf<ChannelQueue<Job>>();
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task OtherConfigurations_UseTheOrderedStore(int variant, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            _ = variant switch
            {
                0 => c.AddQueue<Job, Consumer>(o => o.UseLifo()),
                1 => c.AddQueue<Job, Consumer>(o => o.Capacity = 10),
                2 => c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = j => $"{j.Id}"),
                3 => c.AddQueue<Job, Consumer>(o => o.UseProcessor<FifoQueueProcessor<Job>>()),
                _ => c.AddBatchQueue<Job, BatchConsumer>(),
            }
        );

        _ = await Assert.That(host.Queue.GetType()).IsEqualTo(typeof(InMemoryQueue<Job>));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task EveryStore_KeepsTheEnqueueOrderAcrossDelayedItems(
        bool ordered,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(ordered);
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
    [Arguments(false)]
    [Arguments(true)]
    public async Task EveryStore_CountsPendingAndDueItemsAsDiscarded(bool ordered, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(ordered);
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
    [Arguments(false)]
    [Arguments(true)]
    public async Task EveryStore_ConsumesEveryItemOfConcurrentProducersInTheirOrder(
        bool ordered,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = Create(ordered);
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

    // A capacity that is never reached is enough to get the ordered store.
    private static TestHost Create(bool ordered) =>
        TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.Capacity = ordered ? int.MaxValue : null));
}
