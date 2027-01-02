namespace NetEvolve.Pulse.Queues;

using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// A queue on a message broker: sends items and, if there is a consumer, runs the one worker that receives them.
/// </summary>
internal sealed partial class BrokerQueue<TItem> : IQueueHandler<TItem>, IHostedService, IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);

    private readonly IQueueBroker _broker;
    private readonly bool _useDelay;
    private readonly QueueExecutor<TItem>? _executor;
    private readonly TimeSpan _drainTimeout;
    private readonly IPayloadSerializer _serializer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _initialization = new(1, 1);

    // Stops the receiving of further items.
    private readonly CancellationTokenSource _stop = new();

    // Cancels the running attempt once the drain time is used up.
    private readonly CancellationTokenSource _abort = new();

    private volatile bool _initialized;
    private IQueueReceiver? _receiver;
    private Task? _worker;
    private int _disposed;

    public BrokerQueue(
        IServiceProvider services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, TItem, CancellationToken, Task>? consume
    )
    {
        var broker = options.Broker!;
        _broker = broker.CreateBroker(services, broker.QueueName ?? typeof(TItem).ToString());
        _useDelay = broker.UseDelay;
        _executor = consume is null ? null : new QueueExecutor<TItem>(services, options, consume);
        _drainTimeout = options.ShutdownDrainTimeout;
        _serializer = services.GetRequiredService<IPayloadSerializer>();
        _timeProvider = services.GetRequiredService<TimeProvider>();
        _logger = services.GetRequiredService<ILogger<QueueProcessor<TItem>>>();
    }

    /// <inheritdoc />
    public async Task EnqueueAsync(
        TItem item,
        QueueEnqueueOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(item);
        cancellationToken.ThrowIfCancellationRequested();
        InMemoryQueue<TItem>.Validate(options);

        var now = _timeProvider.GetUtcNow();
        var due = options?.Delay is { } delay ? now + delay : options?.DueAt;
        if (due <= now)
        {
            due = null;
        }

        if (due is not null && !_useDelay)
        {
            throw new NotSupportedException(
                $"Set '{nameof(QueueBrokerOptions.UseDelay)}' to delay items of the queue of '{typeof(TItem)}'."
            );
        }

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await _broker.SendAsync(_serializer.SerializeToBytes(item), due, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        if (_executor is { } executor)
        {
            var stop = _stop.Token;
            _worker = Task.Run(() => RunAsync(executor, stop), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return AbortAsync();
        }

        return DrainAsync(cancellationToken);
    }

    // Gives the running attempt the drain time, then returns what is unsettled to the broker.
    private async Task DrainAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_worker is not { } worker)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);

        // A zero timeout cancels right away.
        using var drain = new CancellationTokenSource(InMemoryQueue<TItem>.Cap(_drainTimeout), _timeProvider);
        using var onDrainTimeout = drain.Token.Register(_abort.Cancel);
        using var onHostTimeout = cancellationToken.Register(_abort.Cancel);

        // A consumer that ignores its token must not block the shutdown beyond the host's limit.
        _ = await Task.WhenAny(worker, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);

        // Also covers a consumer that does not come back.
        await CloseReceiverAsync().ConfigureAwait(false);
    }

    // The host is out of time: cancel the running work and do not wait for it.
    private async Task AbortAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _abort.CancelAsync().ConfigureAwait(false);
        await CloseReceiverAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _stop.CancelAsync().ConfigureAwait(false);
        await _abort.CancelAsync().ConfigureAwait(false);
        await CloseReceiverAsync().ConfigureAwait(false);
        await _broker.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
        _abort.Dispose();
        _initialization.Dispose();
    }

    // For containers that are disposed synchronously.
#pragma warning disable VSTHRD002 // Nothing to deadlock on: no awaited call captures the context.
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
#pragma warning restore VSTHRD002

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_initialized)
        {
            return;
        }

        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized)
            {
                await _broker.InitializeAsync(cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }
        }
        finally
        {
            _ = _initialization.Release();
        }
    }

    private async Task RunAsync(QueueExecutor<TItem> executor, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var receiver = await _broker.CreateReceiverAsync(stop).ConfigureAwait(false);
                _receiver = receiver;

                while (!stop.IsCancellationRequested)
                {
                    await ProcessNextAsync(executor, receiver, stop).ConfigureAwait(false);
                }
            }
#pragma warning disable CA1031 // A lost connection or channel must not end the worker.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                // Cancellation by the shutdown is expected; the loop then ends by its condition.
                if (!stop.IsCancellationRequested)
                {
                    LogReceiverFailed(_logger, ex, typeof(TItem));
                    await CloseReceiverAsync().ConfigureAwait(false);

                    // Never throws.
                    _ = await Task.WhenAny(Task.Delay(ReconnectDelay, _timeProvider, stop)).ConfigureAwait(false);
                }
            }
        }

        // Also closes a receiver that was created while the queue was being stopped.
        await CloseReceiverAsync().ConfigureAwait(false);
    }

    private async Task ProcessNextAsync(QueueExecutor<TItem> executor, IQueueReceiver receiver, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();

        var message = await receiver.ReceiveAsync(stop).ConfigureAwait(false);

        if (!TryDeserialize(message, out var item))
        {
            await receiver.DeadLetterAsync(message, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        bool succeeded;
        try
        {
            succeeded = await executor.ExecuteAsync(item, _abort.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Whatever a canceled consumer throws, the item goes back to the broker.
        catch (Exception) when (_abort.IsCancellationRequested)
#pragma warning restore CA1031
        {
            await receiver.AbandonAsync(message, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        // Settling is not canceled by a shutdown, otherwise the consumed item would be delivered again.
        if (succeeded)
        {
            await receiver.CompleteAsync(message, CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            await receiver.DeadLetterAsync(message, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private bool TryDeserialize(QueueBrokerMessage message, out TItem item)
    {
        try
        {
            item = _serializer.Deserialize<TItem>(AsArray(message.Body))!;
            if (item is not null)
            {
                return true;
            }

            LogUnreadable(_logger, null, typeof(TItem));
        }
#pragma warning disable CA1031 // An unreadable message must not stop the queue.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            item = default!;
            LogUnreadable(_logger, ex, typeof(TItem));
        }

        return false;
    }

    // Hands over the array of the receiver if the body covers it completely, otherwise a copy.
    private static byte[] AsArray(ReadOnlyMemory<byte> body) =>
        MemoryMarshal.TryGetArray(body, out var segment)
        && segment.Offset == 0
        && segment.Count == segment.Array!.Length
            ? segment.Array
            : body.ToArray();

    private async ValueTask CloseReceiverAsync()
    {
        if (Interlocked.Exchange(ref _receiver, null) is not { } receiver)
        {
            return;
        }

        try
        {
            await receiver.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The broker takes back the messages of a broken receiver on its own.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogReceiverFailed(_logger, ex, typeof(TItem));
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The broker receiver of the queue of {ItemType} failed.")]
    private static partial void LogReceiverFailed(ILogger logger, Exception exception, Type itemType);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "A message of the queue of {ItemType} cannot be read, it is dead-lettered."
    )]
    private static partial void LogUnreadable(ILogger logger, Exception? exception, Type itemType);
}
