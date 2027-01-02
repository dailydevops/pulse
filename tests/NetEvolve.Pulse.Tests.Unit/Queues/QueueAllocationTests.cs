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

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "Decode")]
    private static extern byte[] Decode(AzureQueueStorageQueueReceiver? receiver, string text);

    private static class Accessor<T>
    {
        [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryDeserialize")]
        public static extern bool TryDeserialize(BrokerQueue<T> queue, QueueBrokerMessage message, out T item);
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
