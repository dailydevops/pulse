namespace NetEvolve.Pulse.Internals;

using Azure;
using Azure.Storage.Queues;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Queues;

/// <summary>
/// One queue and its dead-letter queue on Azure Queue Storage, both provisioned outside of Pulse.
/// </summary>
internal sealed class AzureQueueStorageQueueBroker : IQueueBroker
{
    // Items must not be lost if nobody consumes them; the service default is seven days.
    internal static readonly TimeSpan NeverExpires = TimeSpan.FromSeconds(-1);

    private static readonly TimeSpan MaximumDelay = TimeSpan.FromDays(7);

    private readonly string _queueName;
    private readonly QueueClient _queue;
    private readonly QueueClient _deadLetter;
    private readonly int _maxDeliveryCount;
    private readonly ILogger<AzureQueueStorageQueueBroker> _logger;
    private readonly TimeProvider _timeProvider;

    public AzureQueueStorageQueueBroker(
        QueueServiceClient client,
        string queueName,
        int maxDeliveryCount,
        ILogger<AzureQueueStorageQueueBroker> logger,
        TimeProvider timeProvider
    )
    {
        _queueName = queueName;
        _queue = client.GetQueueClient(queueName);
        _deadLetter = client.GetQueueClient($"{queueName}-dead-letter");
        _maxDeliveryCount = maxDeliveryCount;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>Declares nothing, it only checks as far as the permissions of the application allow.</remarks>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await VerifyAsync(_queue, _queueName, cancellationToken).ConfigureAwait(false);
        await VerifyAsync(_deadLetter, $"{_queueName}-dead-letter", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SendAsync(
        ReadOnlyMemory<byte> body,
        DateTimeOffset? dueAt,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // A delayed message is one that stays invisible until it is due.
        TimeSpan? invisible = null;
        if (dueAt is { } due && due - _timeProvider.GetUtcNow() is var delay && delay > TimeSpan.Zero)
        {
            if (delay > MaximumDelay)
            {
                throw new NotSupportedException("Azure Queue Storage delays an item by seven days at most.");
            }

            // The service counts whole seconds; rounding up keeps the item from arriving early.
            invisible = TimeSpan.FromSeconds(Math.Ceiling(delay.TotalSeconds));
        }

        // Base64, because the service only stores text.
        _ = await _queue
            .SendMessageAsync(Convert.ToBase64String(body.Span), invisible, NeverExpires, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IQueueReceiver> CreateReceiverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.FromResult<IQueueReceiver>(
            new AzureQueueStorageQueueReceiver(
                _queueName,
                _queue,
                _deadLetter,
                _maxDeliveryCount,
                _logger,
                _timeProvider
            )
        );
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static async Task VerifyAsync(QueueClient queue, string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            // Peeking changes nothing and needs no more than the permission to read messages.
            _ = await queue.PeekMessagesAsync(1, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            throw new InvalidOperationException(
                $"The Azure Queue Storage queue '{name}' does not exist. Pulse does not create it.",
                ex
            );
        }
        catch (RequestFailedException ex) when (ex.Status == 403)
        {
            // An application that only sends cannot check; the first operation reports what is wrong.
        }
    }
}
