namespace NetEvolve.Pulse.Internals;

using Azure.Messaging.ServiceBus;
using NetEvolve.Pulse.Queues;

/// <summary>
/// A peek-lock receiver that renews the lock of the unsettled message, or of the session, which covers it.
/// </summary>
internal sealed class AzureServiceBusQueueReceiver : IQueueReceiver
{
    private static readonly TimeSpan MinimumRenewalDelay = TimeSpan.FromSeconds(1);

    private readonly ServiceBusReceiver _receiver;
    private readonly TimeProvider _timeProvider;

    // The queue holds at most one message unsettled.
    private Delivery? _unsettled;

    // Ends the pending receive and the renewal of the session lock.
    private readonly CancellationTokenSource _closed = new();

    // Outlives a canceled ReceiveAsync, so that no message gets lost in between.
    private Task<Delivery>? _pending;
    private int _disposed;

    public AzureServiceBusQueueReceiver(ServiceBusReceiver receiver, TimeProvider timeProvider)
    {
        _receiver = receiver;
        _timeProvider = timeProvider;

        if (receiver is ServiceBusSessionReceiver session)
        {
            _ = KeepLockedAsync(() => session.SessionLockedUntil, session.RenewSessionLockAsync, _closed.Token);
        }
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
        SettleAsync((Delivery)message, x => _receiver.CompleteMessageAsync(x, cancellationToken));

    /// <inheritdoc />
    public ValueTask AbandonAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        SettleAsync((Delivery)message, x => _receiver.AbandonMessageAsync(x, cancellationToken: cancellationToken));

    /// <inheritdoc />
    public ValueTask DeadLetterAsync(QueueBrokerMessage message, CancellationToken cancellationToken = default) =>
        SettleAsync((Delivery)message, x => _receiver.DeadLetterMessageAsync(x, cancellationToken: cancellationToken));

    /// <inheritdoc />
    /// <remarks>
    /// Closing a Service Bus receiver keeps the message lock, so an unsettled message is abandoned first.
    /// </remarks>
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
            catch (ServiceBusException)
            {
                // The lock expires on its own.
            }
        }

        await _receiver.DisposeAsync().ConfigureAwait(false);
        _closed.Dispose();
    }

    private async Task<Delivery> NextAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ServiceBusReceivedMessage? message = null;
        while (message is null)
        {
            // Returns null if nothing arrives within the try timeout of the client.
            message = await _receiver.ReceiveMessageAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var delivery = new Delivery(message);
        _unsettled = delivery;

        // A session receiver holds the messages by its session lock.
        if (_receiver is not ServiceBusSessionReceiver)
        {
            _ = KeepLockedAsync(
                () => message.LockedUntil,
                token => _receiver.RenewMessageLockAsync(message, token),
                delivery.Settled.Token
            );
        }

        return delivery;
    }

    // Renews at half of the remaining lock time until canceled. Never throws: once a lock is lost, the next receive
    // or settlement reports it.
    private async Task KeepLockedAsync(
        Func<DateTimeOffset> lockedUntil,
        Func<CancellationToken, Task> renew,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            while (true)
            {
                var half = (lockedUntil() - _timeProvider.GetUtcNow()) / 2;
                var delay = half > MinimumRenewalDelay ? half : MinimumRenewalDelay;
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);

                try
                {
                    await renew(cancellationToken).ConfigureAwait(false);
                }
                catch (ServiceBusException ex) when (ex.IsTransient)
                {
                    // Tried again after the next delay.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Settled or disposed.
        }
        catch (ServiceBusException)
        {
            // The lock is lost.
        }
    }

    private async ValueTask SettleAsync(Delivery delivery, Func<ServiceBusReceivedMessage, Task> settle)
    {
        await delivery.Settled.CancelAsync().ConfigureAwait(false);
        await settle(delivery.Message).ConfigureAwait(false);

        _unsettled = null;
    }

    private sealed class Delivery(ServiceBusReceivedMessage message) : QueueBrokerMessage(message.Body.ToMemory())
    {
        public ServiceBusReceivedMessage Message { get; } = message;

        // Stops the renewal of the message lock. Without a timer there is nothing to dispose.
        public CancellationTokenSource Settled { get; } = new();
    }
}
