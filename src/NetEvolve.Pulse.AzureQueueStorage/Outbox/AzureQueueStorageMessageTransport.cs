namespace NetEvolve.Pulse.Outbox;

using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Azure.Identity;
using Azure.Storage.Queues;
using Microsoft.Extensions.Options;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Outbox;

/// <summary>
/// Azure Queue Storage transport implementation for the outbox processor.
/// </summary>
/// <remarks>
/// The <see cref="QueueClient"/> is lazily initialized on first use. If
/// <see cref="AzureQueueStorageTransportOptions.CreateQueueIfNotExists"/> is <see langword="true"/>,
/// the queue is created automatically during initialization.
/// Messages are wrapped in an envelope, JSON-serialized with the configured <see cref="JsonSerializerOptions"/> and
/// Base64-encoded before sending. The envelope property names are fixed, see <see cref="AzureQueueStorageEnvelope"/>.
/// Raw message size must not exceed 48 KB (the Azure Queue Storage Base64-encoded limit of 64 KB).
/// </remarks>
public sealed class AzureQueueStorageMessageTransport : IMessageTransport, IDisposable
{
    internal const int MaxMessageSizeInBytes = 48 * 1024; // Raw 48 KB limit (64 KB after Base64 encoding)

    private readonly AzureQueueStorageTransportOptions _options;
    private readonly JsonTypeInfo<AzureQueueStorageEnvelope> _envelopeTypeInfo;
    private readonly QueueClient? _queueClientOverride;
    private readonly TimeSpan? _timeToLive;
    private readonly SemaphoreSlim _initLock = new SemaphoreSlim(1, 1);
    private QueueClient? _queueClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="AzureQueueStorageMessageTransport"/> class.
    /// </summary>
    /// <param name="options">The configured transport options.</param>
    /// <param name="jsonSerializerOptions">The configured JSON serializer options, or <see langword="null"/> for the defaults.</param>
    internal AzureQueueStorageMessageTransport(
        IOptions<AzureQueueStorageTransportOptions> options,
        IOptions<JsonSerializerOptions>? jsonSerializerOptions = null
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _timeToLive = NormalizeTimeToLive(_options.MessageTimeToLive);
        _envelopeTypeInfo = CreateEnvelopeTypeInfo(jsonSerializerOptions?.Value);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AzureQueueStorageMessageTransport"/> class
    /// with a pre-built queue client. Used for testing.
    /// </summary>
    /// <param name="options">The configured transport options.</param>
    /// <param name="queueClient">A pre-built queue client to use instead of creating one from options.</param>
    /// <param name="jsonSerializerOptions">The configured JSON serializer options, or <see langword="null"/> for the defaults.</param>
    internal AzureQueueStorageMessageTransport(
        IOptions<AzureQueueStorageTransportOptions> options,
        QueueClient queueClient,
        IOptions<JsonSerializerOptions>? jsonSerializerOptions = null
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(queueClient);
        _options = options.Value;
        _timeToLive = NormalizeTimeToLive(_options.MessageTimeToLive);
        _queueClientOverride = queueClient;
        _envelopeTypeInfo = CreateEnvelopeTypeInfo(jsonSerializerOptions?.Value);
    }

    /// <inheritdoc />
    public void Dispose() => _initLock.Dispose();

    /// <inheritdoc />
    public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(message);

        var rawBytes = SerializeMessage(message);

        if (rawBytes.Length > MaxMessageSizeInBytes)
        {
            throw new InvalidOperationException(
                $"Message size {rawBytes.Length} bytes exceeds the Azure Queue Storage limit of {MaxMessageSizeInBytes} bytes (48 KB raw / 64 KB Base64-encoded)."
            );
        }

        var base64 = Convert.ToBase64String(rawBytes);
        var queueClient = await GetQueueClientAsync(cancellationToken).ConfigureAwait(false);
        _ = await queueClient
            .SendMessageAsync(
                base64,
                visibilityTimeout: _options.MessageVisibilityTimeout,
                timeToLive: _timeToLive,
                cancellationToken: cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SendBatchAsync(IEnumerable<OutboxMessage> messages, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(messages);

        foreach (var message in messages)
        {
            await SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Maps <see cref="Timeout.InfiniteTimeSpan"/> to <see cref="AzureQueueStorageTransportOptions.NeverExpires"/>,
    /// because the client truncates to whole seconds and would send <c>0</c> instead of <c>-1</c>.
    /// </summary>
    /// <param name="timeToLive">The configured time-to-live.</param>
    /// <returns>The time-to-live passed to the queue client.</returns>
    private static TimeSpan? NormalizeTimeToLive(TimeSpan? timeToLive) =>
        timeToLive is { } value && AzureQueueStorageTransportOptions.IsNeverExpires(value)
            ? AzureQueueStorageTransportOptions.NeverExpires
            : timeToLive;

    private byte[] SerializeMessage(OutboxMessage message) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new AzureQueueStorageEnvelope(
                message.Id,
                message.EventType.ToOutboxEventTypeName(),
                message.Payload,
                message.CorrelationId,
                message.CausationId,
                message.CreatedAt
            ),
            _envelopeTypeInfo
        );

    /// <summary>
    /// Creates the envelope contract from a copy of the configured <see cref="JsonSerializerOptions"/>, with
    /// <see cref="AzureQueueStorageJsonSerializerContext"/> appended as fallback resolver, so converters, encoder and
    /// other settings apply while the envelope stays serializable without reflection.
    /// <see cref="JsonSerializerOptions.DefaultIgnoreCondition"/>, <see cref="JsonSerializerOptions.ReferenceHandler"/>
    /// and <see cref="JsonSerializerOptions.WriteIndented"/> are reset, so they cannot change the envelope shape or size.
    /// </summary>
    /// <param name="configured">The configured options, or <see langword="null"/> to use the internal defaults.</param>
    /// <returns>The contract used to write the envelope.</returns>
    private static JsonTypeInfo<AzureQueueStorageEnvelope> CreateEnvelopeTypeInfo(JsonSerializerOptions? configured)
    {
        // Copy instead of mutating, the configured instance is shared and may already be read-only.
        // Settings that change the envelope shape or size are pinned, the wire format stays stable.
        var options = new JsonSerializerOptions(configured ?? new JsonSerializerOptions())
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            ReferenceHandler = null,
            WriteIndented = false,
        };

        // The envelope is Base64-encoded into a queue, never embedded in HTML. The default encoder would write every
        // quote of the payload as six bytes and waste most of the size limit.
        options.Encoder ??= JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.TypeInfoResolverChain.Add(AzureQueueStorageJsonSerializerContext.Default);
#if NET11_0_OR_GREATER
        return options.GetTypeInfo<AzureQueueStorageEnvelope>();
#else
        return (JsonTypeInfo<AzureQueueStorageEnvelope>)options.GetTypeInfo(typeof(AzureQueueStorageEnvelope));
#endif
    }

    [SuppressMessage(
        "Maintainability",
        "CA1508:Avoid dead conditional code",
        Justification = "Double-checked locking: the inner null check guards against concurrent initialization after the semaphore is acquired."
    )]
    private async Task<QueueClient> GetQueueClientAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_queueClientOverride is not null)
        {
            return _queueClientOverride;
        }

        if (_queueClient is not null)
        {
            return _queueClient;
        }

        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-check after acquiring the lock (double-checked locking pattern).
            if (_queueClient is not null)
            {
                return _queueClient;
            }

            var clientOptions = new QueueClientOptions(QueueClientOptions.ServiceVersion.V2025_11_05);

            QueueClient client;

            if (!string.IsNullOrWhiteSpace(_options.ConnectionString))
            {
                client = new QueueClient(_options.ConnectionString, _options.QueueName, clientOptions);
            }
            else
            {
                var queueUri = new Uri(_options.QueueServiceUri!, _options.QueueName);
                client = new QueueClient(queueUri, new DefaultAzureCredential(), clientOptions);
            }

            if (_options.CreateQueueIfNotExists)
            {
                _ = await client.CreateIfNotExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            }

            _queueClient = client;
            return _queueClient;
        }
        finally
        {
            _ = _initLock.Release();
        }
    }
}
