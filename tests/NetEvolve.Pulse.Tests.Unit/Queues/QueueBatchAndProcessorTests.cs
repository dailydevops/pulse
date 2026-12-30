namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Batching and custom queue processors.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueBatchAndProcessorTests
{
    [Test]
    public async Task Batch_HandsOverFullBatchesImmediatelyAndRestAfterMaxWait(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                o.BatchMaxWait = TimeSpan.FromSeconds(5);
            })
        );
        await host.EnqueueAsync([1, 2, 3], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(4));
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");

        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(2, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2,3");
    }

    [Test]
    public async Task Batch_SplitsMorePendingItemsIntoSeveralBatches(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
            })
        );
        await host.EnqueueAsync([1, 2, 3, 4], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2,3+4");
    }

    [Test]
    public async Task Batch_WithLifo_HandsOverNewestFirst(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                _ = o.UseLifo();
            })
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2+1");
    }

    [Test]
    public async Task Batch_DelayedItemBecomingDue_CompletesTheBatchBeforeTheDeadline(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                o.BatchMaxWait = TimeSpan.FromSeconds(5);
            })
        );
        await host.EnqueueAsync([1], cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(1), cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");
    }

    [Test]
    public async Task Batch_DelayedItemDueAfterTheDeadline_DoesNotHoldBackTheBatch(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                o.BatchMaxWait = TimeSpan.FromSeconds(5);
            })
        );
        await host.EnqueueAsync([1], cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(10), cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await host.Recorder.WaitForAsync(1, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");

        // The wait of item 2 starts when it becomes due, not when it was enqueued.
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await host.Recorder.WaitForAsync(2, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Batch_WithZeroMaxWait_HandsOverWhatIsThere(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchMaxWait = TimeSpan.Zero;
            })
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");
    }

    [Test]
    public async Task Batch_WithUnlimitedMaxWait_HandsOverFullBatchesOnly(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                o.BatchMaxWait = TimeSpan.MaxValue;
            })
        );
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromDays(1), cancellationToken);
        await host.EnqueueAsync([2], cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");
        _ = await Assert.That(host.Log.Messages).IsEmpty();
    }

    [Test]
    public async Task Batch_LargerThanTheCapacity_IsHandedOverAfterMaxWait(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 3;
                o.Capacity = 2;
                o.FullMode = QueueFullMode.Reject;
            })
        );
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");
    }

    [Test]
    public async Task CustomProcessor_SelectsTheNextItem(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.UseProcessor<HighestIdProcessor>())
        );
        await host.EnqueueAsync([2, 3, 1], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2,1");
    }

    [Test]
    public async Task CustomProcessor_IsTakenFromTheServiceProviderIfRegistered(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var processor = new ScriptedProcessor();
        await using var host = TestHost.Create(c =>
        {
            _ = c.Services.AddSingleton(processor);
            _ = c.AddQueue<Job, Consumer>(o => o.UseProcessor<ScriptedProcessor>());
        });
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(processor.Calls).IsEqualTo(1);
    }

    [Test]
    public async Task CustomProcessor_SeesTheEligibleItemsOldestFirst(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var seen = new List<string>();
        var processor = new ScriptedProcessor
        {
            Select = (items, _) =>
            {
                var untyped = new List<QueuedItem<Job>>();
                // The non-generic enumeration has to yield the same items.
                foreach (var entry in (System.Collections.IEnumerable)items)
                {
                    untyped.Add((QueuedItem<Job>)entry);
                }

                seen.Add($"{items.Count}:{string.Join('+', untyped.Select(x => x.Item.Id))}:{items.Newest.Item.Id}");
                return items.Oldest;
            },
        };
        await using var host = TestHost.Create(c =>
        {
            _ = c.Services.AddSingleton(processor);
            _ = c.AddQueue<Job, Consumer>(o => o.UseProcessor<ScriptedProcessor>());
        });
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.EnqueueDelayedAsync(3, TimeSpan.FromSeconds(10), cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(string.Join(',', seen)).IsEqualTo("2:1+2:2,1:2:2");
    }

    [Test]
    public async Task CustomProcessor_Throwing_IsLoggedAndAskedAgainAfterOneSecond(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var processor = new ScriptedProcessor
        {
            Select = (items, call) => call == 2 ? throw new InvalidOperationException("processor") : items.Oldest,
        };
        await using var host = TestHost.Create(c =>
        {
            _ = c.Services.AddSingleton(processor);
            _ = c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 3;
                _ = o.UseProcessor<ScriptedProcessor>();
            });
        });
        await host.EnqueueAsync([1, 2, 3], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(1), cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEmpty();
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(1, cancellationToken);

        // The item selected before the failure is not lost.
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2+3");
        _ = await Assert.That(host.Log.Entries.Select(x => x.Exception?.Message)).Contains("processor");
    }

    [Test]
    public async Task CustomProcessor_ReturningAnItemThatIsNotEligible_IsRejected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        QueuedItem<Job>? first = null;
        // The second call returns the item that the first call has already taken.
        var processor = new ScriptedProcessor { Select = (items, call) => call == 2 ? first! : first = items.Oldest };
        await using var host = TestHost.Create(c =>
        {
            _ = c.Services.AddSingleton(processor);
            _ = c.AddQueue<Job, Consumer>(o => o.UseProcessor<ScriptedProcessor>());
        });
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
        _ = await Assert
            .That(host.Log.Entries.Select(x => x.Exception?.Message))
            .Contains("SelectNext must return one of the eligible items.");
    }

    private sealed class HighestIdProcessor : QueueProcessor<Job>
    {
        protected internal override QueuedItem<Job> SelectNext(EligibleItemCollection<Job> items) =>
            items.MaxBy(x => x.Item.Id)!;
    }

    private sealed class ScriptedProcessor : QueueProcessor<Job>
    {
        public int Calls { get; private set; }

        public Func<EligibleItemCollection<Job>, int, QueuedItem<Job>> Select { get; set; } =
            static (items, _) => items.Oldest;

        protected internal override QueuedItem<Job> SelectNext(EligibleItemCollection<Job> items) =>
            Select(items, ++Calls);
    }
}
