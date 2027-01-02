namespace NetEvolve.Pulse.Internals;

using Azure;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Queues;

/// <summary>
/// Polls one message at a time and keeps the unsettled message invisible to other consumers.
/// </summary>
internal sealed partial class AzureQueueStorageQueueReceiver : IQueueReceiver
{
    // How long a message stays invisible after the last renewal, for example after a crash.
    private static readonly TimeSpan VisibilityTimeout = TimeSpan.FromSeconds(30);

    // Leaves room for further attempts before the message gets visible.
    private static readonly TimeSpan RenewalRetryDelay = TimeSpan.FromSeconds(1);

    // A settlement waits for the renewal in flight, so a hung request must not block the shutdown for long.
    private static readonly TimeSpan RenewalTimeout = TimeSpan.FromSeconds(10);

    // The service has no long polling, so an empty queue is polled with a growing pause.
    private static readonly TimeSpan MinimumPollDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaximumPollDelay = TimeSpan.FromSeconds(1);

    private readonly string _queueName;
    private readonly QueueClient _queue;
    private readonly QueueClient _deadLetter;
    private readonly int _maxDeliveryCount;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;

    // The queue holds at most one message unsettled.
    private Delivery? _unsettled;

    // Ends the pending receive.
    private readonly CancellationTokenSource _closed = new();

    // Outlives a canceled ReceiveAsync, so that no message gets lost in between.
    private Task<Delivery>? _pending;
    private int _disposed;

    public AzureQueueStorageQueueReceiver(
        string queueName,
        QueueClient queue,
        QueueClient deadLetter,
        int maxDeliveryCount,
        ILogger logger,
        TimeProvider timeProvider
    )
    {
        _queueName = queueName;
        _queue = queue;
        _deadLetter = deadLetter;
        _maxDeliveryCount = maxDeliveryCount;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async ValueTask<QueueBrokerMessage> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var pending = _pending ??= NextAsync(_closed.Token);
        try
        {
            var delivery = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
            _pending = null;
            return delivery;
        }
        catch when (pending.IsFaulted || pending.IsCanceled)
        {
            _pending = null;
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask CompleteAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        SettleAsync((Delivery)message, x =>
            _queue.DeleteMessageAsync(x.Message.MessageId, x.PopReceipt, cancellationToken)
        );

    /// <inheritdoc />
    public ValueTask AbandonAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        SettleAsync((Delivery)message, x =>
            _queue.UpdateMessageAsync(
                x.Message.MessageId,
                x.PopReceipt,
                (string?)null,
                TimeSpan.Zero,
                cancellationToken
            )
        );

    /// <inheritdoc />
    public ValueTask DeadLetterAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        SettleAsync((Delivery)message, x => MoveToDeadLetterAsync(x.Message, x.PopReceipt, cancellationToken));

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _closed.CancelAsync().ConfigureAwait(false);
        if (_pending is { } pending)
        {
            // A message that has arrived in the meantime is abandoned below.
            _ = await Task.WhenAny(pending).ConfigureAwait(false);
        }

        if (_unsettled is { } delivery)
        {
            try
            {
                await AbandonAsync(delivery, CancellationToken.None).ConfigureAwait(false);
            }
            catch (RequestFailedException)
            {
                // The message gets visible on its own.
            }
        }

        _closed.Dispose();
    }

    private async Task<Delivery> NextAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var pause = MinimumPollDelay;
        while (true)
        {
            QueueMessage? message = await _queue
                .ReceiveMessageAsync(VisibilityTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (message is not null)
            {
                // The service has no delivery limit, so a message that crashes the consumer would come back forever.
                if (message.DequeueCount > _maxDeliveryCount)
                {
                    LogDeliveryLimitExceeded(_logger, message.MessageId, _queueName, message.DequeueCount);
                    await MoveToDeadLetterAsync(message, message.PopReceipt, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var delivery = new Delivery(message);
                _unsettled = delivery;
                delivery.Renewal = KeepInvisibleAsync(delivery, delivery.Settled.Token);
                return delivery;
            }

            await Task.Delay(pause, _timeProvider, cancellationToken).ConfigureAwait(false);
            pause = pause * 2 < MaximumPollDelay ? pause * 2 : MaximumPollDelay;
        }
    }

    // Sends before it deletes, so that a failure in between duplicates the item instead of losing it.
    private async Task MoveToDeadLetterAsync(
        QueueMessage message,
        string popReceipt,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await _deadLetter
            .SendMessageAsync(
                message.Body.ToString(),
                null,
                AzureQueueStorageQueueBroker.NeverExpires,
                cancellationToken
            )
            .ConfigureAwait(false);
        _ = await _queue.DeleteMessageAsync(message.MessageId, popReceipt, cancellationToken).ConfigureAwait(false);
    }

    // Renews at half of the visibility timeout until the message is settled, and shortly after a failed attempt.
    // Never throws: once a message is lost, its settlement reports it. Settling cancels only the pause, so that no new
    // pop receipt gets lost; the request itself is canceled by its own timeout alone.
    private async Task KeepInvisibleAsync(Delivery delivery, CancellationToken settled)
    {
        settled.ThrowIfCancellationRequested();

        var pause = VisibilityTimeout / 2;
        while (true)
        {
            // Never throws, also not when canceled.
            _ = await Task.WhenAny(Task.Delay(pause, _timeProvider, settled)).ConfigureAwait(false);
            if (settled.IsCancellationRequested)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(RenewalTimeout, _timeProvider);
            try
            {
                var receipt = await _queue
                    .UpdateMessageAsync(
                        delivery.Message.MessageId,
                        delivery.PopReceipt,
                        (string?)null,
                        VisibilityTimeout,
                        timeout.Token
                    )
                    .ConfigureAwait(false);
                delivery.PopReceipt = receipt.Value.PopReceipt;
                pause = VisibilityTimeout / 2;
            }
#pragma warning disable CA1031 // Anything else, also the timeout, may pass; the next attempt follows shortly.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                if (ex is RequestFailedException { Status: 404 })
                {
                    return;
                }

                pause = RenewalRetryDelay;
            }
        }
    }

    private async ValueTask SettleAsync(Delivery delivery, Func<Delivery, Task> settle)
    {
        await delivery.Settled.CancelAsync().ConfigureAwait(false);
        // Waits for a renewal in flight, so that its pop receipt is the one that settles.
        if (delivery.Renewal is { } renewal)
        {
            _ = await Task.WhenAny(renewal).ConfigureAwait(false);
        }

        await settle(delivery).ConfigureAwait(false);

        _unsettled = null;
    }

    // A text that is not Base64 gets no body, so that the queue dead-letters it as unreadable.
    private static byte[] Decode(string text)
    {
        // The exact decoded length: four characters are three bytes, minus the padding. Whitespace does not count.
        var span = text.AsSpan();
        var significant = span.Length - span.Count(' ') - span.Count('\t') - span.Count('\r') - span.Count('\n');
        var bytes = new byte[Math.Max(0, (significant / 4 * 3) - span.Count('='))];
        return Convert.TryFromBase64String(text, bytes, out _) ? bytes : [];
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Message {MessageId} of the queue '{QueueName}' is dead-lettered after {DequeueCount} deliveries."
    )]
    private static partial void LogDeliveryLimitExceeded(
        ILogger logger,
        string messageId,
        string queueName,
        long dequeueCount
    );

    private sealed class Delivery(QueueMessage message) : QueueBrokerMessage(Decode(message.Body.ToString()))
    {
        public QueueMessage Message { get; } = message;

        // Changes with every update of the message.
        public string PopReceipt { get; set; } = message.PopReceipt;

        public Task? Renewal { get; set; }

        // Stops the renewal. Without a timer there is nothing to dispose.
        public CancellationTokenSource Settled { get; } = new();
    }
}
