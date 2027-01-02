namespace NetEvolve.Pulse.Outbox;

using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Interceptors;
using NetEvolve.Pulse.Internals;

/// <summary>
/// Background service that processes outbox messages and dispatches them via <see cref="IMessageTransport"/>.
/// Implements reliable message processing with retry logic driven by the polling interval.
/// </summary>
/// <remarks>
/// <para><strong>Processing Flow:</strong></para>
/// <list type="number">
/// <item><description>Poll repository for pending messages</description></item>
/// <item><description>Send each message via transport (single or batch)</description></item>
/// <item><description>Mark successfully sent messages as completed</description></item>
/// <item><description>Mark failed messages for retry or dead letter</description></item>
/// <item><description>Repeat right away while messages are sent successfully; otherwise wait for the polling interval</description></item>
/// </list>
/// <para><strong>Error Handling:</strong></para>
/// <list type="bullet">
/// <item><description>Transient failures: Retry once the scheduled retry time is reached. Without exponential backoff
/// the retry time is one <see cref="OutboxProcessorOptions.PollingInterval"/> after the failure, so a message is
/// retried at most once per polling interval</description></item>
/// <item><description>Exceeded retries: Move to dead letter status</description></item>
/// <item><description>Processor errors: Log and continue (resilient)</description></item>
/// </list>
/// <para><strong>Graceful Shutdown:</strong></para>
/// The processor respects cancellation tokens and completes current batch processing
/// before shutdown.
/// </remarks>
internal sealed partial class OutboxProcessorHostedService : BackgroundService
{
    /// <summary>Counter <c>pulse.outbox.processed.total</c> of successfully processed outbox messages.</summary>
    private readonly Counter<long> _processedCounter;

    /// <summary>Counter <c>pulse.outbox.failed.total</c> of failed outbox processing attempts.</summary>
    private readonly Counter<long> _failedCounter;

    /// <summary>Counter <c>pulse.outbox.deadletter.total</c> of outbox messages moved to dead-letter.</summary>
    private readonly Counter<long> _deadLetterCounter;

    /// <summary>
    /// Histogram <c>pulse.outbox.processing.duration</c> of each processing batch, in milliseconds or, with
    /// semantic convention units, in seconds.
    /// </summary>
    private readonly Histogram<double> _processingDurationHistogram;

    /// <summary>Whether the metrics use the units of the OpenTelemetry semantic conventions.</summary>
    private readonly bool _useSemanticConventionUnits;

    /// <summary>
    /// Creates the per-cycle and per-work-item scopes used to resolve the scoped
    /// <see cref="IOutboxRepository"/>. The processor is registered as a singleton hosted service,
    /// while <see cref="IOutboxRepository"/> implementations are registered as scoped (they typically
    /// wrap a <c>DbContext</c>). Resolving the repository directly
    /// in the constructor would create a captive dependency: a single scoped instance (and its
    /// DbContext) held for the entire process lifetime, causing unbounded change-tracker growth and
    /// failing DI validation when <c>ValidateScopes</c>/<c>ValidateOnBuild</c> are enabled. Instead, a
    /// fresh <see cref="IServiceScope"/> is created per polling cycle (and per parallel work item
    /// during batch fan-out) and disposed once that unit of work completes.
    /// </summary>
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>The transport used to deliver outbox messages to their destination.</summary>
    private readonly IMessageTransport _transport;

    /// <summary>The application lifetime used to defer processing until the application has fully started.</summary>
    private readonly IHostApplicationLifetime _lifetime;

    /// <summary>The resolved processor configuration options controlling polling, batch size, and retry behaviour.</summary>
    private readonly OutboxProcessorOptions _options;

    /// <summary>The logger used for diagnostic output during processing cycles.</summary>
    private readonly ILogger<OutboxProcessorHostedService> _logger;

    /// <summary>The time provider used for retry scheduling and the polling delays.</summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>Cached count of pending outbox messages, refreshed each polling cycle.</summary>
    private long _pendingCount;

    /// <summary>The optional encryptor for payloads at rest.</summary>
    private readonly IOutboxMessageEncryptor? _encryptor;

    /// <summary>
    /// Instance-scoped meter hosting the <c>pulse.outbox.*</c> counters, the duration histogram and the
    /// <c>pulse.outbox.pending</c> observable gauge. The gauge callback captures this service instance, so the
    /// instrument lifetime is bound to the service lifetime by disposing this meter in <see cref="Dispose"/>
    /// instead of publishing on the process-wide static meter, which is never disposed.
    /// </summary>
    private readonly Meter _meter;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxProcessorHostedService"/> class.
    /// </summary>
    /// <param name="scopeFactory">The factory used to create a scope per polling cycle from which the scoped <see cref="IOutboxRepository"/> is resolved.</param>
    /// <param name="transport">The transport for sending messages.</param>
    /// <param name="lifetime">The application lifetime for coordinating startup and shutdown.</param>
    /// <param name="options">The processor configuration options.</param>
    /// <param name="logger">The logger for diagnostic output.</param>
    /// <param name="timeProvider">The time provider used for retry scheduling and the polling delays.</param>
    /// <param name="telemetryOptions">The telemetry options; <see langword="null"/> keeps the legacy metric units.</param>
    /// <param name="encryptor">The optional encryptor for payloads at rest.</param>
    public OutboxProcessorHostedService(
        IServiceScopeFactory scopeFactory,
        IMessageTransport transport,
        IHostApplicationLifetime lifetime,
        IOptions<OutboxProcessorOptions> options,
        ILogger<OutboxProcessorHostedService> logger,
        TimeProvider timeProvider,
        IOptions<ActivityAndMetricsOptions>? telemetryOptions = null,
        IOutboxMessageEncryptor? encryptor = null
    )
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _scopeFactory = scopeFactory;
        _transport = transport;
        _lifetime = lifetime;
        _options = options.Value;
        _logger = logger;
        _timeProvider = timeProvider;
        _encryptor = encryptor;

        _useSemanticConventionUnits = telemetryOptions?.Value.UseSemanticConventionUnits ?? false;
        var messageUnit = _useSemanticConventionUnits ? "{message}" : "messages";

        _meter = new Meter(Defaults.Meter.Name, Defaults.Version);

        _processedCounter = _meter.CreateCounter<long>(
            "pulse.outbox.processed.total",
            messageUnit,
            "Cumulative number of successfully processed outbox messages."
        );
        _failedCounter = _meter.CreateCounter<long>(
            "pulse.outbox.failed.total",
            messageUnit,
            "Cumulative number of failed outbox processing attempts."
        );
        _deadLetterCounter = _meter.CreateCounter<long>(
            "pulse.outbox.deadletter.total",
            messageUnit,
            "Cumulative number of outbox messages moved to dead-letter."
        );
        _processingDurationHistogram = TelemetryUnits.CreateDurationHistogram(
            _meter,
            "pulse.outbox.processing.duration",
            "each outbox processing batch",
            _useSemanticConventionUnits
        );

        _ = _meter.CreateObservableGauge(
            "pulse.outbox.pending",
            observeValue: () => Volatile.Read(ref _pendingCount),
            unit: messageUnit,
            description: "Current number of pending outbox messages."
        );
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _meter.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();

        var applicationStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var startedRegistration = _lifetime.ApplicationStarted.Register(() => applicationStarted.TrySetResult());

        try
        {
            await applicationStarted.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        LogProcessorStarted(_logger, _options.PollingInterval, _options.BatchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_options.DisableProcessing)
                {
                    await Task.Delay(_options.PollingInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                // Resolve a fresh scope (and the scoped IOutboxRepository within it) for this single
                // polling cycle only. The scope is disposed at the end of the cycle, ensuring any
                // underlying DbContext is short-lived instead of being captured for the process lifetime.
                using var cycleScope = _scopeFactory.CreateScope();
                var repository = cycleScope.ServiceProvider.GetRequiredService<IOutboxRepository>();

                // Check database health before processing
                var isDatabaseHealthy = await repository.IsHealthyAsync(stoppingToken).ConfigureAwait(false);
                if (!isDatabaseHealthy)
                {
                    LogDatabaseUnhealthy(_logger);
                    await Task.Delay(_options.PollingInterval * 2, _timeProvider, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                // Check transport health before processing
                var isTransportHealthy = await _transport.IsHealthyAsync(stoppingToken).ConfigureAwait(false);
                if (!isTransportHealthy)
                {
                    LogTransportUnhealthy(_logger);
                    await Task.Delay(_options.PollingInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
                    continue;
                }

                var batchStartTime = Stopwatch.GetTimestamp();
                var succeededCount = await ProcessBatchAsync(repository, stoppingToken).ConfigureAwait(false);
                var elapsed = TelemetryUnits.ToDuration(
                    Stopwatch.GetElapsedTime(batchStartTime),
                    _useSemanticConventionUnits
                );

                try
                {
                    _processingDurationHistogram.Record(elapsed);
                }
                catch (Exception ex)
                {
                    LogMetricRecordingWarning(_logger, ex);
                }

                if (succeededCount == 0)
                {
                    // No messages found or none sent successfully, wait before next poll so failing
                    // messages and an unavailable transport are not retried in a hot loop
                    await Task.Delay(_options.PollingInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Graceful shutdown
                break;
            }
            catch (Exception ex)
            {
                LogProcessingCycleError(_logger, ex);

                try
                {
                    await Task.Delay(_options.PollingInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    // Graceful shutdown during the error back-off delay
                    break;
                }
            }
        }

        LogProcessorStopped(_logger);
    }

    /// <summary>
    /// Queries the repository for the current pending message count and updates the cached value.
    /// Exceptions are caught and logged at Warning level so that metric failures never interrupt processing.
    /// </summary>
    /// <param name="repository">The repository resolved for the current polling cycle.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    private async Task RefreshPendingCountAsync(IOutboxRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var count = await repository.GetPendingCountAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _pendingCount, count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogMetricRecordingWarning(_logger, ex);
        }
    }

    /// <summary>
    /// Retrieves and processes a single batch of pending or retriable outbox messages.
    /// Messages are grouped by event type; each group is then dispatched concurrently via
    /// <see cref="ProcessBatchSendAsync"/> or <see cref="ProcessIndividuallyAsync"/> based on the
    /// effective <see cref="OutboxProcessorOptions.EnableBatchSending"/> value for that event type.
    /// </summary>
    /// <remarks>
    /// <para><strong>Processing Strategy:</strong></para>
    /// <list type="bullet">
    /// <item><description>Retrieves up to <see cref="OutboxProcessorOptions.BatchSize"/> pending messages</description></item>
    /// <item><description>Fills remaining capacity with failed messages eligible for retry</description></item>
    /// <item><description>Groups messages by event type to apply per-type configuration overrides</description></item>
    /// <item><description>Processes each group concurrently using <see cref="Parallel.ForEachAsync{TSource}(IEnumerable{TSource}, CancellationToken, Func{TSource, CancellationToken, ValueTask})"/></description></item>
    /// <item><description>Respects cancellation requests for graceful shutdown</description></item>
    /// </list>
    /// <para><strong>Concurrency:</strong></para>
    /// Event type groups are processed in parallel to maximize throughput. However, messages within
    /// a group are processed according to the group's <see cref="OutboxProcessorOptions.EnableBatchSending"/> setting.
    /// </remarks>
    /// <param name="repository">The repository resolved for the current polling cycle.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>The number of messages sent successfully in this batch; <c>0</c> when no messages are available or all of them failed.</returns>
    private async Task<int> ProcessBatchAsync(IOutboxRepository repository, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var batchSize = _options.BatchSize;
        // Refresh the pending count gauge before processing. The gauge is purely observational;
        // dispatch must never depend on it because GetPendingCountAsync is an optional-to-override
        // default interface member and its failures are swallowed by RefreshPendingCountAsync.
        await RefreshPendingCountAsync(repository, cancellationToken).ConfigureAwait(false);

        var messages = await repository.GetPendingAsync(batchSize, cancellationToken).ConfigureAwait(false);
        batchSize -= messages.Count;

        if (batchSize > 0)
        {
            // Also check for failed messages eligible for retry. The highest limit is resolved on every cycle
            // because EventTypeOverrides can change at runtime; the per-message dead-letter decision still
            // applies the effective limit of each event type.
            var failedMessages = await repository
                .GetFailedForRetryAsync(_options.GetHighestMaxRetryCount(), batchSize, cancellationToken)
                .ConfigureAwait(false);
            messages = [.. messages, .. failedMessages];
        }

        if (messages.Count == 0)
        {
            return 0;
        }

        LogProcessingMessages(_logger, messages.Count);

        var succeededCount = 0;

        // Group by event type so per-type EnableBatchSending overrides can be applied
        var messagesByEventType = messages.GroupBy(m => m.EventType).ToDictionary(m => m.Key, m => m.ToArray());

        await Parallel
            .ForEachAsync(messagesByEventType, cancellationToken, async (messageGroup, token) =>
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                // Resolve a dedicated scope (and repository instance) per parallel work item so
                // concurrent branches never share a single scoped repository/DbContext instance.
                using var workItemScope = _scopeFactory.CreateScope();
                var workItemRepository = workItemScope.ServiceProvider.GetRequiredService<IOutboxRepository>();

                var succeeded = _options.GetEffectiveEnableBatchSending(messageGroup.Key)
                    ? await ProcessBatchSendAsync(workItemRepository, messageGroup.Value, token).ConfigureAwait(false)
                    : await ProcessIndividuallyAsync(workItemRepository, messageGroup.Value, token)
                        .ConfigureAwait(false);
                _ = Interlocked.Add(ref succeededCount, succeeded);
            })
            .ConfigureAwait(false);

        // Refresh the pending count gauge after processing so the observed value reflects the
        // post-batch state. Without this, observers may continue to see the pre-batch count
        // until the next polling cycle runs RefreshPendingCountAsync, which races with shutdown.
        await RefreshPendingCountAsync(repository, cancellationToken).ConfigureAwait(false);

        return succeededCount;
    }

    /// <summary>
    /// Sends each message in the batch individually via <see cref="IMessageTransport.SendAsync"/>,
    /// stopping early if the cancellation token is triggered.
    /// </summary>
    /// <remarks>
    /// <para><strong>Processing Model:</strong></para>
    /// Messages are processed sequentially (not concurrently) in the order provided.
    /// Each message's success or failure is tracked independently; failure of one message
    /// does not prevent processing of subsequent messages.
    /// <para><strong>Cancellation Behavior:</strong></para>
    /// Processing stops immediately when the cancellation token is triggered, leaving
    /// remaining messages in the <c>Processing</c> status. The repository reclaims them once
    /// <see cref="OutboxOptions.ProcessingLeaseTimeout"/> (or the provider's own lease option) expires,
    /// and they are processed in a subsequent cycle.
    /// </remarks>
    /// <param name="repository">The repository resolved for this work item.</param>
    /// <param name="messages">The ordered array of outbox messages to process sequentially.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>The number of messages sent successfully.</returns>
    private async Task<int> ProcessIndividuallyAsync(
        IOutboxRepository repository,
        OutboxMessage[] messages,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var succeededCount = 0;
        foreach (var message in messages)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (await ProcessMessageAsync(repository, message, cancellationToken).ConfigureAwait(false))
            {
                succeededCount++;
            }
        }

        return succeededCount;
    }

    /// <summary>
    /// Sends a single outbox message via the transport, then marks it as completed or failed/dead-lettered
    /// based on the outcome. Applies a per-message processing timeout using a linked
    /// <see cref="CancellationTokenSource"/>.
    /// </summary>
    /// <param name="repository">The repository resolved for this work item.</param>
    /// <param name="message">The outbox message to process.</param>
    /// <param name="cancellationToken">A token to monitor for external cancellation requests.</param>
    /// <returns><see langword="true"/> when the message was sent successfully; otherwise <see langword="false"/>.</returns>
    private async Task<bool> ProcessMessageAsync(
        IOutboxRepository repository,
        OutboxMessage message,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var processingTimeout = _options.GetEffectiveProcessingTimeout(message.EventType);

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(processingTimeout);

            var delivery = await OutboxPayloadProtection
                .UnprotectAsync(_encryptor, message, timeoutCts.Token)
                .ConfigureAwait(false);
            await _transport.SendAsync(delivery, timeoutCts.Token).ConfigureAwait(false);
            await repository.MarkAsCompletedAsync(message.Id, cancellationToken).ConfigureAwait(false);

            LogMessageProcessed(_logger, message.Id, message.EventType.Name);

            try
            {
                _processedCounter.Add(1);
            }
            catch (Exception ex)
            {
                LogMetricRecordingWarning(_logger, ex);
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await HandleFailureAsync(repository, message, ex, cancellationToken).ConfigureAwait(false);

            return false;
        }
    }

    /// <summary>
    /// Records a failed delivery: dead letter after the last attempt, otherwise a scheduled retry.
    /// </summary>
    private async Task HandleFailureAsync(
        IOutboxRepository repository,
        OutboxMessage message,
        Exception ex,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var maxRetryCount = _options.GetEffectiveMaxRetryCount(message.EventType);

        LogMessageProcessingFailed(_logger, ex, message.Id, message.RetryCount + 1, maxRetryCount);

        if (message.RetryCount + 1 >= maxRetryCount)
        {
            await repository.MarkAsDeadLetterAsync(message.Id, ex.Message, cancellationToken).ConfigureAwait(false);
            LogMessageMovedToDeadLetter(_logger, message.Id, maxRetryCount);

            try
            {
                _deadLetterCounter.Add(1);
            }
            catch (Exception metricEx)
            {
                LogMetricRecordingWarning(_logger, metricEx);
            }
        }
        else
        {
            var nextRetryAt = ComputeNextRetryAt(_timeProvider.GetUtcNow(), message.RetryCount);

            await repository
                .MarkAsFailedAsync(message.Id, ex.Message, nextRetryAt, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                _failedCounter.Add(1);
            }
            catch (Exception metricEx)
            {
                LogMetricRecordingWarning(_logger, metricEx);
            }
        }
    }

    /// <summary>
    /// Computes when a failed message becomes eligible for its next attempt: the exponential backoff
    /// schedule when <see cref="OutboxProcessorOptions.EnableExponentialBackoff"/> is enabled, otherwise
    /// one <see cref="OutboxProcessorOptions.PollingInterval"/> after <paramref name="now"/>.
    /// </summary>
    /// <param name="now">The time of the failure.</param>
    /// <param name="retryCount">The number of retries already attempted.</param>
    /// <returns>The earliest time of the next attempt.</returns>
    private DateTimeOffset ComputeNextRetryAt(DateTimeOffset now, int retryCount) =>
        _options.EnableExponentialBackoff
            ? _options.ComputeNextRetryAt(now, retryCount)
            : now + _options.PollingInterval;

    /// <summary>
    /// Sends all messages in the batch atomically via <see cref="IMessageTransport.SendBatchAsync"/>.
    /// On success, marks every message as completed. On failure, marks every message as failed or
    /// dead-lettered based on individual retry counts and per-type <see cref="OutboxProcessorOptions.MaxRetryCount"/> overrides.
    /// </summary>
    /// <remarks>
    /// <para><strong>Atomicity Assumptions:</strong></para>
    /// The batch send operation is assumed to be atomic (all-or-nothing). If the transport supports
    /// true atomic delivery, either all messages succeed or all fail. This design avoids the need
    /// to track partial batch success and prevents duplicate message delivery.
    /// <para><strong>Error Handling:</strong></para>
    /// If batch send fails, the processor:
    /// <list type="number">
    /// <item><description>Marks messages exceeding their per-type retry limit as dead-letter</description></item>
    /// <item><description>Marks remaining messages as failed for future retry</description></item>
    /// <item><description>Logs dead-letter transitions for each affected message</description></item>
    /// <item><description>Records metrics for failed and dead-lettered message counts</description></item>
    /// </list>
    /// <para><strong>Timeout Handling:</strong></para>
    /// A per-batch timeout is applied using the global <see cref="OutboxProcessorOptions.ProcessingTimeout"/>,
    /// not per-message timeouts.
    /// </remarks>
    /// <param name="repository">The repository resolved for this work item.</param>
    /// <param name="messages">The ordered array of outbox messages to send as a batch.</param>
    /// <param name="cancellationToken">A token to monitor for external cancellation requests.</param>
    /// <returns>The number of messages sent successfully: all of them, or <c>0</c> when the batch send failed.</returns>
    private async Task<int> ProcessBatchSendAsync(
        IOutboxRepository repository,
        OutboxMessage[] messages,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        OutboxMessage[] deliveries;
        (messages, deliveries) = await UnprotectBatchAsync(repository, messages, cancellationToken)
            .ConfigureAwait(false);

        if (messages.Length == 0)
        {
            return 0;
        }

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.ProcessingTimeout);

            await _transport.SendBatchAsync(deliveries, timeoutCts.Token).ConfigureAwait(false);

            // Mark all as completed in a single batch operation
            var ids = messages.Select(static m => m.Id).ToArray();
            await repository.MarkAsCompletedAsync(ids, cancellationToken).ConfigureAwait(false);

            LogBatchProcessed(_logger, messages.Length);

            try
            {
                _processedCounter.Add(messages.Length);
            }
            catch (Exception ex)
            {
                LogMetricRecordingWarning(_logger, ex);
            }

            return messages.Length;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogBatchSendFailed(_logger, ex);

            // Mark all messages as failed to avoid duplicate delivery from partial failures.
            // Batch implementations should be atomic (all-or-nothing), but if partial success
            // occurred, falling back to individual processing would re-send already-delivered messages.
            // Instead, mark all as failed and let the retry mechanism handle them on next poll.
            // Respect per-event-type MaxRetryCount overrides when determining dead-letter eligibility.
            var deadLetterMessages = messages
                .Where(m => m.RetryCount + 1 >= _options.GetEffectiveMaxRetryCount(m.EventType))
                .Select(m => m.Id)
                .ToArray();
            var failedMessages = messages
                .Where(m => m.RetryCount + 1 < _options.GetEffectiveMaxRetryCount(m.EventType))
                .ToArray();

            // Every failed message gets a retry time, with or without exponential backoff, so it is
            // not retried before one polling interval (or its backoff delay) has passed.
            var now = _timeProvider.GetUtcNow();
            await Parallel
                .ForEachAsync(failedMessages, cancellationToken, async (message, token) =>
                    await repository
                        .MarkAsFailedAsync(message.Id, ex.Message, ComputeNextRetryAt(now, message.RetryCount), token)
                        .ConfigureAwait(false)
                )
                .ConfigureAwait(false);

            await Task.WhenAll(
                    repository.MarkAsDeadLetterAsync(deadLetterMessages, ex.Message, cancellationToken),
                    Parallel.ForEachAsync(
                        messages.Where(m => m.RetryCount + 1 >= _options.GetEffectiveMaxRetryCount(m.EventType)),
                        cancellationToken,
                        (message, _) =>
                        {
                            LogMessageMovedToDeadLetter(
                                _logger,
                                message.Id,
                                _options.GetEffectiveMaxRetryCount(message.EventType)
                            );
                            return ValueTask.CompletedTask;
                        }
                    )
                )
                .ConfigureAwait(false);

            try
            {
                if (failedMessages.Length > 0)
                {
                    _failedCounter.Add(failedMessages.Length);
                }

                if (deadLetterMessages.Length > 0)
                {
                    _deadLetterCounter.Add(deadLetterMessages.Length);
                }
            }
            catch (Exception metricEx)
            {
                LogMetricRecordingWarning(_logger, metricEx);
            }

            return 0;
        }
    }

    /// <summary>
    /// Decrypts a batch. A message that cannot be decrypted fails alone and does not block the others.
    /// </summary>
    private async Task<(OutboxMessage[] Stored, OutboxMessage[] Deliveries)> UnprotectBatchAsync(
        IOutboxRepository repository,
        OutboxMessage[] messages,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var stored = new List<OutboxMessage>(messages.Length);
        var deliveries = new List<OutboxMessage>(messages.Length);

        foreach (var message in messages)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(_options.GetEffectiveProcessingTimeout(message.EventType));

                deliveries.Add(
                    await OutboxPayloadProtection
                        .UnprotectAsync(_encryptor, message, timeoutCts.Token)
                        .ConfigureAwait(false)
                );
                stored.Add(message);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                await HandleFailureAsync(repository, message, ex, cancellationToken).ConfigureAwait(false);
            }
        }

        return ([.. stored], [.. deliveries]);
    }

    /// <summary>Logs that the outbox processor has started with its configured <paramref name="pollingInterval"/> and <paramref name="batchSize"/>.</summary>
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Outbox processor started. Polling interval: {PollingInterval}, Batch size: {BatchSize}"
    )]
    private static partial void LogProcessorStarted(ILogger logger, TimeSpan pollingInterval, int batchSize);

    /// <summary>Logs that the outbox processor has stopped cleanly.</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox processor stopped")]
    private static partial void LogProcessorStopped(ILogger logger);

    /// <summary>Logs an unhandled error that occurred during an outbox processing cycle.</summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "Error during outbox processing cycle")]
    private static partial void LogProcessingCycleError(ILogger logger, Exception exception);

    /// <summary>Logs the number of outbox messages being processed in the current batch.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Processing {MessageCount} outbox messages")]
    private static partial void LogProcessingMessages(ILogger logger, int messageCount);

    /// <summary>Logs that a single outbox message was successfully processed.</summary>
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Successfully processed outbox message {MessageId} of type {EventType}"
    )]
    private static partial void LogMessageProcessed(ILogger logger, Guid messageId, string eventType);

    /// <summary>Logs a warning when processing a single outbox message fails, including attempt progress.</summary>
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Failed to process outbox message {MessageId} (attempt {Attempt}/{MaxAttempts})"
    )]
    private static partial void LogMessageProcessingFailed(
        ILogger logger,
        Exception exception,
        Guid messageId,
        int attempt,
        int maxAttempts
    );

    /// <summary>Logs that a message has exhausted all delivery attempts and been moved to the dead-letter status.</summary>
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Outbox message {MessageId} moved to dead letter after {MaxAttempts} attempts"
    )]
    private static partial void LogMessageMovedToDeadLetter(ILogger logger, Guid messageId, int maxAttempts);

    /// <summary>Logs that a batch of outbox messages was successfully processed.</summary>
    [LoggerMessage(Level = LogLevel.Debug, Message = "Successfully processed batch of {Count} outbox messages")]
    private static partial void LogBatchProcessed(ILogger logger, int count);

    /// <summary>Logs a warning when a batch send operation fails; all messages in the batch will be marked as failed.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Batch send failed; marking all messages as failed")]
    private static partial void LogBatchSendFailed(ILogger logger, Exception exception);

    /// <summary>Logs a warning that the message transport is currently unhealthy and the processing cycle is being skipped.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Message transport is unhealthy, skipping processing cycle")]
    private static partial void LogTransportUnhealthy(ILogger logger);

    /// <summary>Logs a warning when recording an outbox metric fails, so metric errors never interrupt processing.</summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to record outbox metric")]
    private static partial void LogMetricRecordingWarning(ILogger logger, Exception exception);

    /// <summary>Logs an error that the database is currently unhealthy and the processing cycle is being skipped.</summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "Database is unhealthy, skipping processing cycle")]
    private static partial void LogDatabaseUnhealthy(ILogger logger);
}
