namespace NetEvolve.Pulse.Internals;

using System.Threading.Channels;
using NetEvolve.Pulse.Queues;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

/// <summary>
/// A consumer with manual acknowledgement on its own channel; the prefetch limits what is buffered.
/// </summary>
internal sealed class RabbitMqQueueReceiver : IQueueReceiver
{
    private readonly IChannel _channel;
    private readonly Channel<QueueBrokerMessage> _deliveries = Channel.CreateUnbounded<QueueBrokerMessage>();
    private int _disposed;

    private RabbitMqQueueReceiver(IChannel channel) => _channel = channel;

    public static async Task<RabbitMqQueueReceiver> StartAsync(
        IChannel channel,
        string queueName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var receiver = new RabbitMqQueueReceiver(channel);
        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += receiver.OnReceivedAsync;

        // The broker cancels the consumer, for example when the queue is deleted.
        consumer.UnregisteredAsync += (_, _) => receiver.OnLostAsync("The consumer has been canceled.");
        channel.ChannelShutdownAsync += (_, args) => receiver.OnLostAsync(args.ReplyText);

        _ = await channel
            .BasicConsumeAsync(queueName, autoAck: false, consumer, cancellationToken)
            .ConfigureAwait(false);

        return receiver;
    }

    /// <inheritdoc />
    public async ValueTask<QueueBrokerMessage> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await _deliveries.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask CompleteAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        _channel.BasicAckAsync(Tag(message), multiple: false, cancellationToken);

    /// <inheritdoc />
    public ValueTask AbandonAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        _channel.BasicNackAsync(Tag(message), multiple: false, requeue: true, cancellationToken);

    /// <inheritdoc />
    public ValueTask DeadLetterAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        _channel.BasicNackAsync(Tag(message), multiple: false, requeue: false, cancellationToken);

    /// <inheritdoc />
    /// <remarks>Closing the channel returns all unsettled messages to the queue, in their order.</remarks>
    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 ? _channel.DisposeAsync() : ValueTask.CompletedTask;

    private static ulong Tag(QueueBrokerMessage message) => ((Delivery)message).Tag;

    private Task OnReceivedAsync(object sender, BasicDeliverEventArgs args)
    {
        // The body is only valid while this handler runs.
        _ = _deliveries.Writer.TryWrite(new Delivery(args.DeliveryTag, args.Body.ToArray()));
        return Task.CompletedTask;
    }

    private Task OnLostAsync(string reason)
    {
        // Buffered deliveries of a lost consumer cannot be settled anymore; the broker delivers them again.
        while (_deliveries.Reader.TryRead(out _)) { }

        _ = _deliveries.Writer.TryComplete(new IOException(reason));
        return Task.CompletedTask;
    }

    private sealed class Delivery(ulong tag, ReadOnlyMemory<byte> body) : QueueBrokerMessage(body)
    {
        public ulong Tag { get; } = tag;
    }
}
