namespace NetEvolve.Pulse.Tests.Unit.Queues;

using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Queues;

[TestGroup("Queues")]
public sealed class BrokerQueueBodyTests
{
    private static readonly byte[] Source = [1, 2, 3, 4];

    [Test]
    public async Task AsArray_BodyCoversTheArray_HandsOverTheArray() =>
        _ = await Assert.That(ReferenceEquals(Accessor<Job>.AsArray(null, Source), Source)).IsTrue();

    [Test]
    [Arguments(1, 3)]
    [Arguments(0, 3)]
    public async Task AsArray_BodyIsASlice_CopiesTheSlice(int start, int length)
    {
        var result = Accessor<Job>.AsArray(null, Source.AsMemory(start, length));

        _ = await Assert.That(result.AsSpan().SequenceEqual(Source.AsSpan(start, length))).IsTrue();
        _ = await Assert.That(ReferenceEquals(result, Source)).IsFalse();
    }

    [Test]
    public async Task AsArray_BodyIsNotBackedByAnArray_Copies()
    {
        using var owner = new NoArrayMemory(Source);

        var result = Accessor<Job>.AsArray(null, owner.Memory);

        _ = await Assert.That(result.AsSpan().SequenceEqual(Source)).IsTrue();
    }

    private static class Accessor<T>
    {
        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "AsArray")]
        public static extern byte[] AsArray(BrokerQueue<T>? queue, ReadOnlyMemory<byte> body);
    }

    // Does not override TryGetArray, like memory outside of the managed heap.
    private sealed class NoArrayMemory(byte[] content) : MemoryManager<byte>
    {
        public override Span<byte> GetSpan() => content;

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin() => throw new NotSupportedException();

        protected override void Dispose(bool disposing) { }
    }
}
