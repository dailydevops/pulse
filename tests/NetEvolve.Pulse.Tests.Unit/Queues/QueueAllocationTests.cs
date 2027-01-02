namespace NetEvolve.Pulse.Tests.Unit.Queues;

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;

[TestGroup("Queues")]
[NotInParallel("allocation")]
public sealed class QueueAllocationTests
{
    private const int Count = 1000;

    private static readonly Job Item = new(1);

    // The operations measured here complete synchronously, which keeps their allocations on one thread.
    private static async Task<long> MeasureAsync(Func<Task> action)
    {
        var thread = Environment.CurrentManagedThreadId;
        for (var i = 0; i < Count; i++)
        {
            await action();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Count; i++)
        {
            await action();
        }

        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / Count;

        return thread == Environment.CurrentManagedThreadId
            ? bytes
            : throw new InvalidOperationException("A measured operation did not complete synchronously.");
    }

    private static long Measure(Action action, int count = Count)
    {
        for (var i = 0; i < count; i++)
        {
            action();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < count; i++)
        {
            action();
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / count;
    }

    [Test]
    public async Task Lifo_enqueue_without_waiter_allocates_only_the_entry()
    {
        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseLifo()));
        var queue = host.Queue;

        var bytes = await MeasureAsync(() => queue.EnqueueAsync(Item));
        Console.WriteLine($"MEASURE lifo enqueue: {bytes} B/item");

        // QueuedItem plus the node of the sorted set.
        _ = await Assert.That(bytes).IsLessThanOrEqualTo(112);
    }

    [Test]
    public async Task Capacity_that_never_blocks_costs_no_allocation_on_dequeue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var untracked = await DequeueBytesAsync(null, cancellationToken);
        var tracked = await DequeueBytesAsync(int.MaxValue, cancellationToken);
        Console.WriteLine($"MEASURE fifo dequeue: untracked {untracked} B/item, with capacity {tracked} B/item");

        _ = await Assert.That(tracked).IsEqualTo(untracked);
    }

    private static async Task<long> DequeueBytesAsync(int? capacity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.Capacity = capacity));
        var queue = host.Services.GetRequiredService<InMemoryQueue<Job>>();
        var processor = new FifoQueueProcessor<Job>();
        for (var i = 0; i < 2 * Count; i++)
        {
            await queue.EnqueueAsync(Item, cancellationToken: cancellationToken);
        }

        return await MeasureAsync(async () => _ = await queue.NextAsync(processor, CancellationToken.None));
    }

    [Test]
    public async Task Attempt_without_interceptors_allocates_only_the_scope()
    {
        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        var scopes = host.Services.GetRequiredService<IServiceScopeFactory>();
        var executor = new QueueExecutor<Job>(host.Services, new QueueOptions<Job>(), static (_, _, _) =>
            Task.CompletedTask
        );

        // Resolving the (empty) interceptors belongs to the baseline: it is needed to find out that there are none.
        var scope = await MeasureAsync(async () =>
        {
            var created = scopes.CreateAsyncScope();
            _ = created.ServiceProvider.GetServices<IQueueInterceptor<Job>>();
            await created.DisposeAsync();
        });
        var attempt = await MeasureAsync(async () => _ = await executor.ExecuteAsync(Item, CancellationToken.None));
        Console.WriteLine($"MEASURE attempt: scope {scope} B, ExecuteAsync {attempt} B");

        _ = await Assert.That(attempt - scope).IsLessThanOrEqualTo(32);
    }

    [Test]
    public async Task Broker_receive_does_not_copy_the_body_before_deserializing()
    {
        using var broker = new FakeBroker();
        await using var host = TestHost.Create(c =>
        {
            _ = c.AddQueue<Job, Consumer>(o => o.UseBroker(new FakeBrokerOptions(broker)));
            _ = c.Services.AddSingleton<IPayloadSerializer>(new ConstantSerializer());
        });
        var queue = host.Services.GetRequiredService<BrokerQueue<Job>>();
        var message = new QueueBrokerMessage(new byte[64 * 1024]);

        var bytes = Measure(() => _ = Accessor<Job>.TryDeserialize(queue, message, out _));
        Console.WriteLine($"MEASURE broker receive, 64 KiB body: {bytes} B beside the serializer");

        _ = await Assert.That(bytes).IsLessThanOrEqualTo(64);
    }

    [Test]
    public async Task AzureQueueStorage_decode_allocates_only_the_body()
    {
        var text = Convert.ToBase64String(new byte[48 * 1024]);

        var bytes = Measure(() => _ = Decode(null, text), 100);
        Console.WriteLine($"MEASURE AQS decode, 48 KiB payload: {bytes} B");

        _ = await Assert.That(bytes).IsLessThanOrEqualTo((48 * 1024) + 64);
    }

    // Every walk over a SortedSet allocates its enumerator stack. Finding the oldest item without any allocation
    // therefore shows, without any timing, that the delayed items are not scanned.
    [Test]
    public async Task DropOldest_does_not_scan_all_delayed_items(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = Count;
                o.FullMode = QueueFullMode.DropOldest;
            })
        );
        var queue = host.Services.GetRequiredService<InMemoryQueue<Job>>();
        var options = new QueueEnqueueOptions { Delay = TimeSpan.FromDays(1) };
        for (var i = 0; i < Count; i++)
        {
            await queue.EnqueueAsync(Item, options, cancellationToken);
        }

        var bytes = Measure(() => _ = Accessor<Job>.Oldest(queue));
        Console.WriteLine($"MEASURE find the oldest of {Count} delayed items: {bytes} B");

        _ = await Assert.That(bytes).IsEqualTo(0);
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Decode")]
    private static extern byte[] Decode(AzureQueueStorageQueueReceiver? receiver, string text);

    private static class Accessor<T>
    {
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryDeserialize")]
        public static extern bool TryDeserialize(BrokerQueue<T> queue, QueueBrokerMessage message, out T item);

        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Oldest")]
        public static extern QueuedItem<T>? Oldest(InMemoryQueue<T> queue);
    }

    private sealed class ConstantSerializer : IPayloadSerializer
    {
        public string Serialize<T>(T value) => throw new NotSupportedException();

        public string Serialize(object value, Type type) => throw new NotSupportedException();

        public byte[] SerializeToBytes<T>(T value) => throw new NotSupportedException();

        public T? Deserialize<T>(string payload) => throw new NotSupportedException();

        public T? Deserialize<T>(byte[] payload) => (T)(object)Item;
    }
}
