namespace NetEvolve.Pulse.Internals;

using Azure.Messaging.ServiceBus;
using NetEvolve.Pulse.Queues;

/// <summary>
/// One queue on Azure Service Bus that is provisioned outside of Pulse. It only uses the Send and Listen claims.
/// </summary>
internal sealed class AzureServiceBusQueueBroker : IQueueBroker
{
    // All items of a queue with strict order share one session, so that one consumer at a time holds them.
    internal const string SessionId = "pulse";

    // Never used for messages, so that the startup check does not take the session of the consumers.
    private const string ProbeSessionId = "pulse.probe";

    private static readonly TimeSpan SessionRetryDelay = TimeSpan.FromSeconds(1);

    private readonly ServiceBusClient _client;
    private readonly string _queueName;
    private readonly bool _strictOrder;
    private readonly TimeProvider _timeProvider;
    private readonly Lazy<ServiceBusSender> _sender;

    public AzureServiceBusQueueBroker(
        ServiceBusClient client,
        string queueName,
        bool strictOrder,
        TimeProvider timeProvider
    )
    {
        _client = client;
        _queueName = queueName;
        _strictOrder = strictOrder;
        _timeProvider = timeProvider;
        _sender = new Lazy<ServiceBusSender>(() => client.CreateSender(queueName));
    }

    /// <inheritdoc />
    /// <remarks>Declares nothing: reading or creating a queue definition would require the Manage claim.</remarks>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_queueName.All(x => char.IsAsciiLetterOrDigit(x) || x is '.' or '-' or '_' or '/'))
        {
            throw new InvalidOperationException(
                $"'{_queueName}' is not a valid name of an Azure Service Bus queue, set "
                    + $"'{nameof(QueueBrokerOptions.QueueName)}'."
            );
        }

        bool requiresSession;
        try
        {
            // Only a queue with sessions accepts a session receiver, and accepting one needs the Listen claim only.
            var probe = await _client
                .AcceptSessionAsync(_queueName, ProbeSessionId, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            await probe.DisposeAsync().ConfigureAwait(false);
            requiresSession = true;
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.SessionCannotBeLocked)
        {
            requiresSession = true;
        }
        catch (InvalidOperationException)
        {
            requiresSession = false;
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
            throw new InvalidOperationException(
                $"The Azure Service Bus queue '{_queueName}' does not exist. Pulse does not create it.",
                ex
            );
        }
        catch (UnauthorizedAccessException)
        {
            // An application that only sends cannot check the queue; the first item reports what is wrong.
            return;
        }

        if (requiresSession != _strictOrder)
        {
            throw new NotSupportedException(
                _strictOrder
                    ? $"The Azure Service Bus queue '{_queueName}' does not require sessions, which "
                        + $"'{nameof(QueueBrokerOptions.StrictOrder)}' needs. The Basic tier has none."
                    : $"The Azure Service Bus queue '{_queueName}' requires sessions, set "
                        + $"'{nameof(QueueBrokerOptions.StrictOrder)}'."
            );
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

        var message = new ServiceBusMessage(body) { ContentType = "application/json" };
        if (_strictOrder)
        {
            message.SessionId = SessionId;
        }

        if (dueAt is { } due)
        {
            message.ScheduledEnqueueTime = due;
        }

        await _sender.Value.SendMessageAsync(message, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Nothing is prefetched, so only the message that is being consumed is locked. With strict order, completes when
    /// this instance gets the session.
    /// </remarks>
    public async Task<IQueueReceiver> CreateReceiverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_strictOrder)
        {
            var receiver = _client.CreateReceiver(
                _queueName,
                new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock }
            );
            return new AzureServiceBusQueueReceiver(receiver, _timeProvider);
        }

        while (true)
        {
            try
            {
                var session = await _client
                    .AcceptSessionAsync(_queueName, SessionId, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                return new AzureServiceBusQueueReceiver(session, _timeProvider);
            }
            // Another instance is the active consumer, this one stands by.
            catch (ServiceBusException ex)
                when (ex.Reason
                        is ServiceBusFailureReason.SessionCannotBeLocked
                            or ServiceBusFailureReason.ServiceTimeout
                )
            {
                await Task.Delay(SessionRetryDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _sender.IsValueCreated ? _sender.Value.DisposeAsync() : ValueTask.CompletedTask;
}
