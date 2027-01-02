namespace NetEvolve.Pulse.Queues;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Runs one item through the consumer: a scope and the interceptors per attempt, retries and the failure callback.
/// Shared by the in-process queues and the broker queues.
/// </summary>
internal sealed partial class QueueExecutor<TItem>
{
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromHours(1);

    private readonly QueueOptions<TItem> _options;
    private readonly Func<IServiceProvider, TItem, CancellationToken, Task> _consume;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    public QueueExecutor(
        IServiceProvider services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, TItem, CancellationToken, Task> consume
    )
    {
        _options = options;
        _consume = consume;
        _scopeFactory = services.GetRequiredService<IServiceScopeFactory>();
        _timeProvider = services.GetRequiredService<TimeProvider>();
        _logger = services.GetRequiredService<ILogger<QueueProcessor<TItem>>>();
    }

    // Returns false if the item still failed after all retries and has been reported.
    public async Task<bool> ExecuteAsync(TItem item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await AttemptAsync(item, cancellationToken).ConfigureAwait(false);
                return true;
            }
#pragma warning disable CA1031 // Any consumer failure is retried or reported.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                if (attempt >= _options.MaxRetryCount)
                {
                    await ReportAsync(item, ex, cancellationToken).ConfigureAwait(false);
                    return false;
                }

                LogRetry(_logger, ex, typeof(TItem), attempt + 1, _options.MaxRetryCount);

                var factor = Math.Pow(2, attempt);
                var delay = TimeSpan.FromTicks(
                    (long)Math.Min(_options.RetryBaseDelay.Ticks * factor, MaxRetryDelay.Ticks)
                );
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task AttemptAsync(TItem item, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scope = _scopeFactory.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;
            var interceptors = provider.GetServices<IQueueInterceptor<TItem>>().ToArray();

            // Without interceptors the consumer is called directly, which needs no pipeline.
            var attempt =
                interceptors.Length == 0
                    ? _consume(provider, item, cancellationToken)
                    : InterceptAsync(provider, interceptors, item, cancellationToken);
            await attempt.ConfigureAwait(false);
        }
    }

    // A method of its own, so that the closures of the pipeline are only allocated if there are interceptors.
    private Task InterceptAsync(
        IServiceProvider provider,
        IQueueInterceptor<TItem>[] interceptors,
        TItem item,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        Func<TItem, CancellationToken, Task> pipeline = (current, token) => _consume(provider, current, token);

        // Wrap from last to first, so that the first registered interceptor is the outermost one.
        for (var i = interceptors.Length - 1; i >= 0; i--)
        {
            var interceptor = interceptors[i];
            var next = pipeline;
            pipeline = (current, token) => interceptor.HandleAsync(current, next, token);
        }

        return pipeline(item, cancellationToken);
    }

    private async Task ReportAsync(TItem item, Exception exception, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        LogFailed(_logger, exception, typeof(TItem));

        if (_options.OnFailed is not { } onFailed)
        {
            return;
        }

        try
        {
            var scope = _scopeFactory.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await onFailed(scope.ServiceProvider, item, exception, cancellationToken).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // A faulty callback must not stop the queue.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogCallbackFailed(_logger, ex, typeof(TItem));
        }
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Attempt for a queue of {ItemType} failed, retry {Retry} of {MaxRetryCount}."
    )]
    private static partial void LogRetry(
        ILogger logger,
        Exception exception,
        Type itemType,
        int retry,
        int maxRetryCount
    );

    [LoggerMessage(Level = LogLevel.Error, Message = "Giving up on an item of the queue of {ItemType}.")]
    private static partial void LogFailed(ILogger logger, Exception exception, Type itemType);

    [LoggerMessage(Level = LogLevel.Error, Message = "The failure callback of the queue of {ItemType} failed.")]
    private static partial void LogCallbackFailed(ILogger logger, Exception exception, Type itemType);
}
