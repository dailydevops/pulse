namespace NetEvolve.Pulse.Tests.Unit.Queues;

using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using NetEvolve.Pulse.Queues;

/// <summary>A broker queue in memory that records what the queue does with it.</summary>
internal sealed class FakeBroker : IQueueBroker, IDisposable
{
    private readonly Channel<QueueBrokerMessage> _messages = Channel.CreateUnbounded<QueueBrokerMessage>();
    private readonly SemaphoreSlim _signal = new(0);
    private int _seen;

    public ConcurrentQueue<string> Log { get; } = new();

    public ConcurrentQueue<(string Body, DateTimeOffset? DueAt)> Sent { get; } = new();

    public string QueueName { get; set; } = string.Empty;

    public Exception? InitializeFailure { get; set; }

    public bool FailNextReceive { get; set; }

    public bool Disposed { get; private set; }

    public bool FailClose { get; set; }

    public bool BlockReceiverCreation { get; set; }

    public string Entries => string.Join(' ', Log);

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Add("init");
        return InitializeFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }

    public Task SendAsync(
        ReadOnlyMemory<byte> body,
        DateTimeOffset? dueAt,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        Sent.Enqueue((Encoding.UTF8.GetString(body.Span), dueAt));
        Add("send");
        return Task.CompletedTask;
    }

    public Task<IQueueReceiver> CreateReceiverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Add("receiver");
        return BlockReceiverCreation ? BlockAsync(cancellationToken) : Task.FromResult<IQueueReceiver>(NewReceiver());
    }

    private static async Task<IQueueReceiver> BlockAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new OperationCanceledException(cancellationToken);
    }

#pragma warning disable CA2000 // The queue owns the receiver.
    private Receiver NewReceiver() => new(this);
#pragma warning restore CA2000

    public void Deliver(params string[] bodies)
    {
        foreach (var body in bodies)
        {
            _ = _messages.Writer.TryWrite(new QueueBrokerMessage(Encoding.UTF8.GetBytes(body)));
        }
    }

    // The timeout only turns a hanging test into a failing one; no test depends on its length.
    public async Task WaitForAsync(int total, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        for (; _seen < total; _seen++)
        {
            if (!await _signal.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
            {
                throw new TimeoutException($"Expected {total} entries, got '{Entries}'.");
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    public void Dispose() => _signal.Dispose();

    private void Add(string entry)
    {
        Log.Enqueue(entry);
        _ = _signal.Release();
    }

    private sealed class Receiver(FakeBroker broker) : IQueueReceiver
    {
        public async ValueTask<QueueBrokerMessage> ReceiveAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (broker.FailNextReceive)
            {
                broker.FailNextReceive = false;
                throw new IOException("connection lost");
            }

            return await broker._messages.Reader.ReadAsync(cancellationToken);
        }

        public ValueTask CompleteAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
            Settle("complete", message, cancellationToken);

        public ValueTask AbandonAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
            Settle("abandon", message, cancellationToken);

        public ValueTask DeadLetterAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
            Settle("dead-letter", message, cancellationToken);

        public ValueTask DisposeAsync()
        {
            broker.Add("closed");
            return broker.FailClose
                ? ValueTask.FromException(new IOException("already gone"))
                : ValueTask.CompletedTask;
        }

        private ValueTask Settle(string kind, QueueBrokerMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            broker.Add($"{kind}:{Encoding.UTF8.GetString(message.Body.Span)}");
            return ValueTask.CompletedTask;
        }
    }
}
