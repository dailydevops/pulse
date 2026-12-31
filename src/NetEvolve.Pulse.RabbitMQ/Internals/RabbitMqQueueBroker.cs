namespace NetEvolve.Pulse.Internals;

using System.Text;
using NetEvolve.Pulse.Queues;
using RabbitMQ.Client;

/// <summary>
/// One durable quorum queue and its dead-letter queue, addressed through the default exchange.
/// </summary>
internal sealed class RabbitMqQueueBroker : IQueueBroker
{
    // The first version that delivers a message of a quorum queue at the time given by x-opt-delivery-time.
    private static readonly Version DelayVersion = new(4, 4);

    private readonly IConnection _connection;
    private readonly string _queueName;
    private readonly string _deadLetterQueueName;
    private readonly bool _strictOrder;
    private readonly bool _useDelay;
    private readonly SemaphoreSlim _publishGate = new(1, 1);
    private IChannel? _publishChannel;

    public RabbitMqQueueBroker(IConnection connection, string queueName, bool strictOrder, bool useDelay)
    {
        _connection = connection;
        _queueName = queueName;
        _deadLetterQueueName = queueName + ".dead-letter";
        _strictOrder = strictOrder;
        _useDelay = useDelay;
    }

    /// <inheritdoc />
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_useDelay)
        {
            VerifyDelaySupport();
        }

        var channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using (channel.ConfigureAwait(false))
        {
            await DeclareAsync(channel, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task SendAsync(
        ReadOnlyMemory<byte> body,
        DateTimeOffset? dueAt,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var properties = new BasicProperties { ContentType = "application/json", Persistent = true };
        if (dueAt is { } due)
        {
            properties.Headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["x-opt-delivery-time"] = due.ToUnixTimeMilliseconds(),
            };
        }

        var channel = await GetPublishChannelAsync(cancellationToken).ConfigureAwait(false);

        // Completes with the publisher confirm; an unroutable message throws.
        await channel
            .BasicPublishAsync(string.Empty, _queueName, mandatory: true, properties, body, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IQueueReceiver> CreateReceiverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // One dispatcher, whatever the connection is configured with, keeps the order of the deliveries.
        var channel = await _connection
            .CreateChannelAsync(
                new CreateChannelOptions(
                    publisherConfirmationsEnabled: false,
                    publisherConfirmationTrackingEnabled: false,
                    consumerDispatchConcurrency: 1
                ),
                cancellationToken
            )
            .ConfigureAwait(false);
        IQueueReceiver? receiver = null;
        try
        {
            // Restores a queue that has been deleted while the application runs.
            await DeclareAsync(channel, cancellationToken).ConfigureAwait(false);

            // One unsettled message at a time: the queue processes one item at a time.
            await channel.BasicQosAsync(0, prefetchCount: 1, global: false, cancellationToken).ConfigureAwait(false);

            receiver = await RabbitMqQueueReceiver
                .StartAsync(channel, _queueName, cancellationToken)
                .ConfigureAwait(false);
            return receiver;
        }
        finally
        {
            if (receiver is null)
            {
                await channel.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_publishChannel is { } channel)
        {
            await channel.DisposeAsync().ConfigureAwait(false);
        }

        _publishGate.Dispose();
    }

    private async Task<IChannel> GetPublishChannelAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _publishGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_publishChannel is { IsOpen: true } open)
            {
                return open;
            }

            if (_publishChannel is { } closed)
            {
                await closed.DisposeAsync().ConfigureAwait(false);
            }

            var options = new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true
            );
            return _publishChannel = await _connection
                .CreateChannelAsync(options, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _ = _publishGate.Release();
        }
    }

    private void VerifyDelaySupport()
    {
        var version =
            _connection.ServerProperties is { } properties
            && properties.TryGetValue("version", out var value)
            && value is byte[] bytes
                ? Encoding.UTF8.GetString(bytes)
                : null;

        // A pre-release such as 4.4.0-rc.1 counts as its release.
        if (!Version.TryParse(version?.Split('-', '+')[0], out var parsed) || parsed < DelayVersion)
        {
            throw new NotSupportedException(
                $"Delayed items of the queue '{_queueName}' require RabbitMQ {DelayVersion} or later, "
                    + $"the broker reports '{version ?? "no version"}'."
            );
        }
    }

    private async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await channel
            .QueueDeclareAsync(
                _deadLetterQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: new Dictionary<string, object?>(StringComparer.Ordinal) { ["x-queue-type"] = "quorum" },
                cancellationToken: cancellationToken
            )
            .ConfigureAwait(false);

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = _deadLetterQueueName,
            // Keeps a failed message until the dead-letter queue has confirmed it; requires reject-publish.
            ["x-dead-letter-strategy"] = "at-least-once",
            ["x-overflow"] = "reject-publish",
        };
        if (_strictOrder)
        {
            arguments["x-single-active-consumer"] = true;
        }

        _ = await channel
            .QueueDeclareAsync(
                _queueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: arguments,
                cancellationToken: cancellationToken
            )
            .ConfigureAwait(false);
    }
}
