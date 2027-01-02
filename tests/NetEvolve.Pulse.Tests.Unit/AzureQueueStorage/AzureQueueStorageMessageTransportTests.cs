namespace NetEvolve.Pulse.Tests.Unit.AzureQueueStorage;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("AzureQueueStorage")]
public sealed class AzureQueueStorageMessageTransportTests
{
    // ── Constructor guards ────────────────────────────────────────────────────

    [Test]
    public async Task Constructor_When_options_is_null_throws_ArgumentNullException()
    {
        IOptions<AzureQueueStorageTransportOptions> options = null!;

        _ = await Assert.That(() => new AzureQueueStorageMessageTransport(options)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task Constructor_With_queueClient_When_options_is_null_throws_ArgumentNullException()
    {
        IOptions<AzureQueueStorageTransportOptions> options = null!;
        var fakeClient = new FakeQueueClient();

        _ = await Assert
            .That(() => new AzureQueueStorageMessageTransport(options, fakeClient))
            .Throws<ArgumentNullException>();
    }

    [Test]
    public async Task Constructor_With_queueClient_When_queueClient_is_null_throws_ArgumentNullException()
    {
        var options = Options.Create(
            new AzureQueueStorageTransportOptions { ConnectionString = "UseDevelopmentStorage=true" }
        );
        QueueClient nullClient = null!;

        _ = await Assert
            .That(() => new AzureQueueStorageMessageTransport(options, nullClient))
            .Throws<ArgumentNullException>();
    }

    // ── SendAsync null guard ──────────────────────────────────────────────────

    [Test]
    public async Task SendAsync_When_message_is_null_throws_ArgumentNullException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);

        _ = await Assert.That(() => transport.SendAsync(null!, cancellationToken)).Throws<ArgumentNullException>();
    }

    // ── SendAsync happy path ──────────────────────────────────────────────────

    [Test]
    public async Task SendAsync_Sends_base64_encoded_message(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.SentMessages).HasSingleItem();

        var sentBase64 = fakeClient.SentMessages[0];
        var decodedBytes = Convert.FromBase64String(sentBase64);
        var json = Encoding.UTF8.GetString(decodedBytes);

        _ = await Assert.That(json).IsNotNullOrEmpty();
        using var doc = JsonDocument.Parse(json);
        _ = await Assert.That(doc.RootElement.GetProperty("id").GetGuid()).IsEqualTo(message.Id);
        _ = await Assert
            .That(doc.RootElement.GetProperty("eventType").GetString())
            .IsEqualTo(message.EventType.ToOutboxEventTypeName());
        _ = await Assert.That(doc.RootElement.GetProperty("payload").GetString()).IsEqualTo(message.Payload);
    }

    [Test]
    public async Task SendAsync_Writes_all_envelope_properties(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);
        var message = CreateOutboxMessage();
        message.CausationId = "cause-456";

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );
        var root = doc.RootElement;

        using (Assert.Multiple())
        {
            _ = await Assert.That(root.EnumerateObject().Count()).IsEqualTo(6);
            _ = await Assert.That(root.GetProperty("id").GetGuid()).IsEqualTo(message.Id);
            _ = await Assert
                .That(root.GetProperty("eventType").GetString())
                .IsEqualTo(message.EventType.ToOutboxEventTypeName());
            _ = await Assert.That(root.GetProperty("payload").GetString()).IsEqualTo(message.Payload);
            _ = await Assert.That(root.GetProperty("correlationId").GetString()).IsEqualTo("corr-123");
            _ = await Assert.That(root.GetProperty("causationId").GetString()).IsEqualTo("cause-456");
            _ = await Assert.That(root.GetProperty("createdAt").GetDateTimeOffset()).IsEqualTo(message.CreatedAt);
        }
    }

    [Test]
    public async Task SendAsync_With_custom_converter_honors_configured_JsonSerializerOptions(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(
            fakeClient,
            new JsonSerializerOptions { Converters = { new UnixSecondsDateTimeOffsetConverter() } }
        );
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );

        _ = await Assert
            .That(doc.RootElement.GetProperty("createdAt").GetInt64())
            .IsEqualTo(message.CreatedAt.ToUnixTimeSeconds());
    }

    [Test]
    public async Task SendAsync_With_custom_naming_policy_keeps_envelope_property_names(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(
            fakeClient,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper }
        );
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );

        _ = await Assert
            .That(doc.RootElement.EnumerateObject().Select(property => property.Name))
            .IsEquivalentTo(["id", "eventType", "payload", "correlationId", "causationId", "createdAt"]);
    }

    [Test]
    public async Task SendAsync_With_ignore_null_values_keeps_all_envelope_properties(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(
            fakeClient,
            new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }
        );
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );

        _ = await Assert.That(doc.RootElement.GetProperty("causationId").ValueKind).IsEqualTo(JsonValueKind.Null);
    }

    [Test]
    public async Task SendAsync_With_unrelated_source_generated_resolver_writes_envelope(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(
            fakeClient,
            new JsonSerializerOptions { TypeInfoResolver = UnrelatedJsonSerializerContext.Default }
        );
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );

        _ = await Assert.That(doc.RootElement.GetProperty("id").GetGuid()).IsEqualTo(message.Id);
    }

    [Test]
    public async Task SendAsync_With_preserve_reference_handler_keeps_envelope_property_set(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(
            fakeClient,
            new JsonSerializerOptions { ReferenceHandler = ReferenceHandler.Preserve }
        );
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );

        _ = await Assert
            .That(doc.RootElement.EnumerateObject().Select(property => property.Name))
            .IsEquivalentTo(["id", "eventType", "payload", "correlationId", "causationId", "createdAt"]);
    }

    [Test]
    public async Task SendAsync_With_ignore_default_values_keeps_all_envelope_properties(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(
            fakeClient,
            new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault }
        );
        var message = CreateOutboxMessage();
        message.Id = Guid.Empty;
        message.CreatedAt = default;

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(
            Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]))
        );

        _ = await Assert
            .That(doc.RootElement.EnumerateObject().Select(property => property.Name))
            .IsEquivalentTo(["id", "eventType", "payload", "correlationId", "causationId", "createdAt"]);
    }

    [Test]
    public async Task SendAsync_With_write_indented_writes_compact_envelope(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient, new JsonSerializerOptions { WriteIndented = true });
        var message = CreateOutboxMessage();

        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

        var json = Encoding.UTF8.GetString(Convert.FromBase64String(fakeClient.SentMessages[0]));

        _ = await Assert.That(json).DoesNotContain("\n");
    }

    [Test]
    public async Task SendAsync_Passes_visibility_timeout_when_configured(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        var timeout = TimeSpan.FromMinutes(5);
        var options = Options.Create(
            new AzureQueueStorageTransportOptions
            {
                ConnectionString = "UseDevelopmentStorage=true",
                MessageVisibilityTimeout = timeout,
            }
        );
        using var transport = new AzureQueueStorageMessageTransport(options, fakeClient);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.LastVisibilityTimeout).IsEqualTo(timeout);
    }

    [Test]
    public async Task SendAsync_Does_not_pass_visibility_timeout_when_not_configured(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.LastVisibilityTimeout).IsNull();
    }

    [Test]
    public async Task SendAsync_Passes_time_to_live_when_configured(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        var timeToLive = TimeSpan.FromDays(30);
        using var transport = CreateTransport(fakeClient, timeToLive);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.TimeToLives.Single()).IsEqualTo(timeToLive);
    }

    [Test]
    public async Task SendAsync_Does_not_pass_time_to_live_when_not_configured(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.TimeToLives.Single()).IsNull();
    }

    [Test]
    public async Task SendAsync_Passes_minus_one_second_when_time_to_live_is_infinite(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient, Timeout.InfiniteTimeSpan);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.TimeToLives.Single()).IsEqualTo(TimeSpan.FromSeconds(-1));
    }

    [Test]
    public async Task SendBatchAsync_Passes_time_to_live_for_each_message(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        var timeToLive = TimeSpan.FromHours(12);
        using var transport = CreateTransport(fakeClient, timeToLive);

        await transport
            .SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(fakeClient.TimeToLives).IsEquivalentTo(new TimeSpan?[] { timeToLive, timeToLive });
    }

    // ── SendAsync oversized message ───────────────────────────────────────────

    [Test]
    public async Task SendAsync_When_message_exceeds_48KB_throws_InvalidOperationException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);

        // Create a large payload that exceeds 48 KB raw
        var largePayload = new string('x', 50 * 1024);
        var message = CreateOutboxMessage(payload: largePayload);

        _ = await Assert
            .That(() => transport.SendAsync(message, cancellationToken))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task SendAsync_When_message_is_small_does_not_throw(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);
        var message = CreateOutboxMessage();

        // This should not throw
        await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);
        _ = await Assert.That(fakeClient.SentMessages).HasSingleItem();
    }

    // ── SendBatchAsync ────────────────────────────────────────────────────────

    [Test]
    public async Task SendBatchAsync_When_messages_is_null_throws_ArgumentNullException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);

        _ = await Assert.That(() => transport.SendBatchAsync(null!, cancellationToken)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task SendBatchAsync_When_messages_is_empty_does_nothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);

        await transport.SendBatchAsync([], cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.SentMessages).IsEmpty();
    }

    [Test]
    public async Task SendBatchAsync_Sends_each_message_sequentially(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage(), CreateOutboxMessage() };

        await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(fakeClient.SentMessages.Count).IsEqualTo(3);
    }

    [Test]
    public async Task SendBatchAsync_When_one_message_is_oversized_throws_InvalidOperationException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeQueueClient();
        using var transport = CreateTransport(fakeClient);
        var largePayload = new string('x', 50 * 1024);
        var messages = new[]
        {
            CreateOutboxMessage(),
            CreateOutboxMessage(payload: largePayload),
            CreateOutboxMessage(),
        };

        _ = await Assert
            .That(() => transport.SendBatchAsync(messages, cancellationToken))
            .Throws<InvalidOperationException>();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static AzureQueueStorageMessageTransport CreateTransport(FakeQueueClient fakeClient)
    {
        var options = Options.Create(
            new AzureQueueStorageTransportOptions { ConnectionString = "UseDevelopmentStorage=true" }
        );
        return new AzureQueueStorageMessageTransport(options, fakeClient);
    }

    private static AzureQueueStorageMessageTransport CreateTransport(FakeQueueClient fakeClient, TimeSpan timeToLive)
    {
        var options = Options.Create(
            new AzureQueueStorageTransportOptions
            {
                ConnectionString = "UseDevelopmentStorage=true",
                MessageTimeToLive = timeToLive,
            }
        );
        return new AzureQueueStorageMessageTransport(options, fakeClient);
    }

    private static AzureQueueStorageMessageTransport CreateTransport(
        FakeQueueClient fakeClient,
        JsonSerializerOptions jsonSerializerOptions
    )
    {
        var options = Options.Create(
            new AzureQueueStorageTransportOptions { ConnectionString = "UseDevelopmentStorage=true" }
        );
        return new AzureQueueStorageMessageTransport(options, fakeClient, Options.Create(jsonSerializerOptions));
    }

    private static OutboxMessage CreateOutboxMessage(string? payload = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = typeof(TestOutboxEvent),
            Payload = payload ?? """{"data":"test"}""",
            CorrelationId = "corr-123",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            RetryCount = 0,
        };

    // ── Fakes ─────────────────────────────────────────────────────────────────

    private sealed class FakeQueueClient : QueueClient
    {
        public List<string> SentMessages { get; } = [];
        public TimeSpan? LastVisibilityTimeout { get; private set; }
        public List<TimeSpan?> TimeToLives { get; } = [];
        public int CreateIfNotExistsCallCount { get; private set; }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Reliability",
            "CA2000:Dispose objects before losing scope",
            Justification = "FakeAzureResponse is passed to Response.FromValue and immediately returned; its Dispose is a no-op."
        )]
        public override Task<Response<SendReceipt>> SendMessageAsync(
            string messageText,
            TimeSpan? visibilityTimeout = null,
            TimeSpan? timeToLive = null,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            SentMessages.Add(messageText);
            LastVisibilityTimeout = visibilityTimeout;
            TimeToLives.Add(timeToLive);
            var receipt = QueuesModelFactory.SendReceipt(
                messageId: Guid.NewGuid().ToString(),
                insertionTime: DateTimeOffset.UtcNow,
                expirationTime: DateTimeOffset.UtcNow.AddDays(7),
                popReceipt: "pop-receipt",
                timeNextVisible: DateTimeOffset.UtcNow
            );
            return Task.FromResult(Response.FromValue(receipt, new FakeAzureResponse()));
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Reliability",
            "CA2000:Dispose objects before losing scope",
            Justification = "FakeAzureResponse is immediately returned as the raw response; its Dispose is a no-op."
        )]
        public override Task<Response> CreateIfNotExistsAsync(
            IDictionary<string, string>? metadata = null,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            CreateIfNotExistsCallCount++;
            return Task.FromResult<Response>(new FakeAzureResponse());
        }
    }

    private sealed class FakeAzureResponse : Response
    {
        public override int Status => 200;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream
        {
            get => null;
            set => _ = value;
        }
        public override string ClientRequestId
        {
            get => string.Empty;
            set => _ = value;
        }

        public override void Dispose() { }

        protected override bool ContainsHeader(string name) => false;

        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];

        protected override bool TryGetHeader(
            string name,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value
        )
        {
            value = null;
            return false;
        }

        protected override bool TryGetHeaderValues(
            string name,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IEnumerable<string>? values
        )
        {
            values = null;
            return false;
        }
    }

    private sealed record TestOutboxEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class UnixSecondsDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options
        ) => DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64());

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value.ToUnixTimeSeconds());
    }

    [Test]
    public async Task SendAsync_accepts_a_30KB_json_payload(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var queue = new FakeQueueClient();
        using var transport = CreateTransport(queue);

        await transport.SendAsync(QuoteMessage(7500), cancellationToken);

        _ = await Assert.That(queue.SentMessages).HasCount(1);
    }

    [Test]
    [Arguments(false, "\\\"a\\\"")]
    [Arguments(true, "\\u0022a\\u0022")]
    public async Task SendAsync_escapes_relaxed_unless_an_encoder_is_configured(
        bool configureEncoder,
        string expected,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var queue = new FakeQueueClient();
        var json = new JsonSerializerOptions { Encoder = configureEncoder ? JavaScriptEncoder.Default : null };
        using var transport = new AzureQueueStorageMessageTransport(
            Options.Create(new AzureQueueStorageTransportOptions { ConnectionString = "UseDevelopmentStorage=true" }),
            queue,
            Options.Create(json)
        );

        await transport.SendAsync(QuoteMessage(1), cancellationToken);

        var envelope = Encoding.UTF8.GetString(Convert.FromBase64String(queue.SentMessages[0]));
        _ = await Assert.That(envelope).Contains(expected);
    }

    private static OutboxMessage QuoteMessage(int items) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = typeof(AzureQueueStorageMessageTransportTests),
            Payload = "{\"items\":[" + string.Join(',', Enumerable.Repeat("\"a\"", items)) + "]}",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
}
