namespace NetEvolve.Pulse.Tests.Unit.Kafka;

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("Kafka")]
public sealed class KafkaMessageTransportTests
{
    [Test]
    public async Task SendAsync_Maps_outbox_message_to_kafka_message(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        var kafkaMessage = producer.ProducedMessages.Single();
        using (Assert.Multiple())
        {
            _ = await Assert.That(kafkaMessage.Key).IsEqualTo(outboxMessage.Id.ToString("D"));
            _ = await Assert.That(kafkaMessage.Value).IsEqualTo(outboxMessage.Payload);
            _ = await Assert
                .That(GetHeader(kafkaMessage, "eventType"))
                .IsEqualTo(outboxMessage.EventType.ToOutboxEventTypeName());
            _ = await Assert.That(GetHeader(kafkaMessage, "contentType")).IsEqualTo("application/json");
            _ = await Assert.That(GetHeader(kafkaMessage, "correlationId")).IsEqualTo(outboxMessage.CorrelationId);
        }
    }

    [Test]
    public async Task SendAsync_Propagates_ProduceException_on_delivery_failure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var expectedError = new Error(ErrorCode.BrokerNotAvailable, "broker unavailable");
        using var producer = new FakeProducer { ProduceAsyncError = expectedError };
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var outboxMessage = CreateOutboxMessage();

        var exception = await Assert.ThrowsAsync<ProduceException<string, string>>(() =>
            transport.SendAsync(outboxMessage, cancellationToken)
        );

        _ = await Assert.That(exception).IsNotNull();
        _ = await Assert.That(exception!.Error.Code).IsEqualTo(ErrorCode.BrokerNotAvailable);
    }

    [Test]
    public async Task SendAsync_Uses_topic_name_resolver_to_determine_topic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin, topicName: "resolved-topic");
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(producer.ProducedTopics.Single()).IsEqualTo("resolved-topic");
    }

    [Test]
    public async Task SendAsync_Routes_to_topic_from_resolver(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin, topicName: "test-topic");
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(producer.ProducedTopics.Single()).IsEqualTo("test-topic");
    }

    [Test]
    public async Task SendBatchAsync_Enqueues_all_messages_and_flushes(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = Enumerable.Range(0, 3).Select(_ => CreateOutboxMessage()).ToArray();

        await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(producer.EnqueuedMessages.Count).IsEqualTo(messages.Length);
        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
    }

    [Test]
    public async Task SendBatchAsync_Collects_delivery_errors_as_AggregateException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var error = new Error(ErrorCode.BrokerNotAvailable, "broker down");
        using var producer = new FakeProducer { DeliveryError = error };
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            transport.SendBatchAsync(messages, cancellationToken)
        );

        _ = await Assert.That(exception).IsNotNull();
        _ = await Assert.That(exception!.InnerExceptions.Count).IsEqualTo(messages.Length);
    }

    // INVARIANT: Even when delivery reports indicate errors, the producer's Flush()
    // MUST be invoked (otherwise enqueued, in-flight messages could be lost on disposal
    // and Acks.All durability is undermined).
    [Test]
    public async Task SendBatchAsync_Flushes_producer_even_when_delivery_errors_occur(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var error = new Error(ErrorCode.BrokerNotAvailable, "down");
        using var producer = new FakeProducer { DeliveryError = error };
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

        _ = await Assert.ThrowsAsync<AggregateException>(() => transport.SendBatchAsync(messages, cancellationToken));

        // The aggregate must wrap the per-message delivery errors after Flush completes.
        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
        _ = await Assert.That(producer.EnqueuedMessages.Count).IsEqualTo(messages.Length);
    }

    // INVARIANT: Synchronous Produce() failures (e.g., local queue full) must also be
    // collected and surfaced via AggregateException after Flush completes.
    [Test]
    public async Task SendBatchAsync_Collects_synchronous_produce_exceptions(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var error = new Error(ErrorCode.Local_QueueFull, "queue full");
        using var producer = new FakeProducer { ThrowOnProduce = error };
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

        var ex = await Assert.ThrowsAsync<AggregateException>(() =>
            transport.SendBatchAsync(messages, cancellationToken)
        );

        _ = await Assert.That(ex!.InnerExceptions.Count).IsEqualTo(messages.Length);
        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
    }

    // INVARIANT: A successful batch must NOT throw and Flush() must be called exactly once.
    [Test]
    public async Task SendBatchAsync_When_all_messages_succeed_calls_Flush_once(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = Enumerable.Range(0, 5).Select(_ => CreateOutboxMessage()).ToArray();

        await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
        _ = await Assert.That(producer.EnqueuedMessages.Count).IsEqualTo(messages.Length);
    }

    // INVARIANT: SendBatchAsync forwards the caller's CancellationToken to IProducer.Flush so a
    // shutdown (cancellation) while flushing surfaces OperationCanceledException rather than
    // blocking indefinitely against an unreachable broker.
    [Test]
    public async Task SendBatchAsync_Forwards_cancellation_token_to_Flush(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = new[] { CreateOutboxMessage() };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await transport.SendBatchAsync(messages, cts.Token).ConfigureAwait(false);

        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
        _ = await Assert.That(producer.FlushCancellationTokens).HasSingleItem();
        // The exact same CT instance the caller passed must reach Flush; otherwise the worker
        // shutdown cannot interrupt an in-flight flush against an unreachable broker.
        _ = await Assert.That(producer.FlushCancellationTokens[0]).IsEqualTo(cts.Token);
    }

    [Test]
    public async Task SendBatchAsync_When_cancellation_requested_during_flush_propagates_OperationCanceledException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        // AutoCreateTopics is disabled so this scenario is isolated to Flush cancellation;
        // EnsureTopicAsync's own (separately tested) cancellation check would otherwise fire first.
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = false }
        );
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await cts.CancelAsync().ConfigureAwait(false);

        // The CT is already cancelled. SendBatchAsync still iterates Produce() (which is the
        // librdkafka enqueue path and intentionally ignores CT), but Flush(ct) must observe the
        // cancellation and throw OperationCanceledException so the worker can shut down
        // promptly instead of hanging on Timeout.InfiniteTimeSpan.
        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => transport.SendBatchAsync(messages, cts.Token));

        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
    }

    // INVARIANT: The final Flush() must be offloaded (e.g. via Task.Run) instead of executed
    // inline on the calling thread. Every prior await in SendBatchAsync completes synchronously
    // against the fakes, so a synchronous Flush() call would block the caller for as long as the
    // gate below is held, and the returned task could never be observed as pending. Releasing the
    // gate from a background delay proves the caller is not blocked while the flush is in flight.
    [Test]
    public async Task SendBatchAsync_Offloads_Flush_instead_of_blocking_the_calling_thread(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var flushGate = new ManualResetEventSlim(false);
        using var producer = new FakeProducer { FlushGate = flushGate };
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var messages = new[] { CreateOutboxMessage() };

        _ = Task.Run(
            async () =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(300), CancellationToken.None).ConfigureAwait(false);
                flushGate.Set();
            },
            CancellationToken.None
        );

        var task = transport.SendBatchAsync(messages, cancellationToken);

        _ = await Assert.That(task.IsCompleted).IsFalse();

        await task.ConfigureAwait(false);

        _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
    }

    [Test]
    public async Task IsHealthyAsync_Returns_true_when_broker_metadata_is_available(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);

        var healthy = await transport.IsHealthyAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(healthy).IsTrue();
        _ = await Assert.That(admin.GetMetadataCallCount).IsEqualTo(1);
    }

    [Test]
    public async Task IsHealthyAsync_Returns_false_when_no_brokers_in_metadata(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 0 };
        await using var transport = CreateTransport(producer, admin);

        var healthy = await transport.IsHealthyAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(healthy).IsFalse();
    }

    [Test]
    public async Task IsHealthyAsync_Returns_false_without_throwing_when_broker_is_unreachable(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { ThrowOnGetMetadata = true };
        await using var transport = CreateTransport(producer, admin);

        var healthy = await transport.IsHealthyAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(healthy).IsFalse();
    }

    // INVARIANT: IsHealthyAsync must observe the caller's CancellationToken promptly instead of
    // always running the blocking GetMetadata() call to completion. With a pre-cancelled token the
    // method must throw OperationCanceledException without reporting a (misleading) health result.
    [Test]
    public async Task IsHealthyAsync_When_cancellation_already_requested_throws_OperationCanceledException_promptly(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await cts.CancelAsync().ConfigureAwait(false);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => transport.IsHealthyAsync(cts.Token));
    }

    [Test]
    public async Task DisposeAsync_Does_not_dispose_injected_producer_or_admin_client(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);

        await transport.DisposeAsync().ConfigureAwait(false);

        var healthy = await transport.IsHealthyAsync(cancellationToken).ConfigureAwait(false);
        _ = await Assert.That(healthy).IsTrue();
    }

    [Test]
    public async Task SendAsync_AutoCreateTopics_true_Creates_topic_before_producing(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
        _ = await Assert.That(admin.CreatedTopics).Count().IsEqualTo(1);
    }

    [Test]
    public async Task SendAsync_AutoCreateTopics_false_Skips_topic_creation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = false }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(0);
    }

    [Test]
    public async Task SendAsync_AutoCreateTopics_only_Creates_topic_once_per_topic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
    }

    [Test]
    [Arguments(ErrorCode.TopicAuthorizationFailed)]
    [Arguments(ErrorCode.ClusterAuthorizationFailed)]
    public async Task SendAsync_When_topic_creation_is_not_authorized_still_produces_message(
        ErrorCode errorCode,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = errorCode,
            TopicExists = true,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(producer.ProducedTopics).IsEquivalentTo(["orders"]);
    }

    [Test]
    [Arguments(ErrorCode.TopicAuthorizationFailed)]
    [Arguments(ErrorCode.ClusterAuthorizationFailed)]
    public async Task SendBatchAsync_When_topic_creation_is_not_authorized_still_enqueues_messages(
        ErrorCode errorCode,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = errorCode,
            TopicExists = true,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

        await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(producer.EnqueuedMessages.Count).IsEqualTo(messages.Length);
            _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task SendAsync_When_topic_creation_is_not_authorized_attempts_creation_only_once_per_topic(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = ErrorCode.TopicAuthorizationFailed,
            TopicExists = true,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
            _ = await Assert.That(producer.ProducedMessages.Count).IsEqualTo(3);
        }
    }

    [Test]
    public async Task SendAsync_When_topic_already_exists_produces_message_and_caches_topic(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1, CreateTopicsErrorCode = ErrorCode.TopicAlreadyExists };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
            _ = await Assert.That(producer.ProducedMessages.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task SendAsync_When_topic_creation_fails_with_other_error_throws_naming_topic_and_option(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1, CreateTopicsErrorCode = ErrorCode.PolicyViolation };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.SendAsync(CreateOutboxMessage(), cancellationToken)
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(exception!.Message).Contains("'orders'");
            _ = await Assert.That(exception.Message).Contains(nameof(KafkaTransportOptions.AutoCreateTopics));
            _ = await Assert.That(exception.InnerException).IsTypeOf<CreateTopicsException>();
            _ = await Assert.That(producer.ProducedMessages).IsEmpty();
        }
    }

    [Test]
    public async Task SendAsync_When_topic_creation_is_not_authorized_and_existence_cannot_be_confirmed_still_produces_message(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = ErrorCode.TopicAuthorizationFailed,
            ThrowOnGetMetadata = true,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
            _ = await Assert.That(producer.ProducedMessages.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task SendBatchAsync_When_topic_creation_fails_for_one_message_still_flushes_enqueued_messages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = ErrorCode.PolicyViolation,
            CreateTopicsErrorTopic = "rejected",
        };
        var accepted = CreateOutboxMessage();
        var rejected = CreateOutboxMessage();
        await using var transport = new KafkaMessageTransport(
            producer,
            admin,
            new DelegateTopicNameResolver(m => m.Id == rejected.Id ? "rejected" : "accepted"),
            Options.Create(new KafkaTransportOptions())
        );

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            transport.SendBatchAsync([accepted, rejected], cancellationToken)
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
            _ = await Assert.That(producer.EnqueuedMessages.Count).IsEqualTo(1);
            _ = await Assert.That(exception!.InnerExceptions.Single()).IsTypeOf<InvalidOperationException>();
        }
    }

    [Test]
    public async Task SendBatchAsync_When_topic_creation_request_fails_still_flushes_enqueued_messages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        var failure = new KafkaException(new Error(ErrorCode.Local_TimedOut));
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsFailure = failure,
            CreateTopicsErrorTopic = "rejected",
        };
        var accepted = CreateOutboxMessage();
        var rejected = CreateOutboxMessage();
        await using var transport = new KafkaMessageTransport(
            producer,
            admin,
            new DelegateTopicNameResolver(m => m.Id == rejected.Id ? "rejected" : "accepted"),
            Options.Create(new KafkaTransportOptions())
        );

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            transport.SendBatchAsync([accepted, rejected], cancellationToken)
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
            _ = await Assert.That(producer.EnqueuedMessages.Count).IsEqualTo(1);
            _ = await Assert.That(exception!.InnerExceptions.Single()).IsSameReferenceAs(failure);
        }
    }

    [Test]
    public async Task SendBatchAsync_When_topic_creation_fails_attempts_creation_only_once_per_batch(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1, CreateTopicsErrorCode = ErrorCode.PolicyViolation };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage(), CreateOutboxMessage() };

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            transport.SendBatchAsync(messages, cancellationToken)
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(1);
            _ = await Assert.That(exception!.InnerExceptions.Count).IsEqualTo(messages.Length);
            _ = await Assert.That(producer.FlushCallCount).IsEqualTo(1);
        }
    }

    [Test]
    public async Task SendAsync_When_topic_creation_fails_retries_creation_on_next_send(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1, CreateTopicsErrorCode = ErrorCode.PolicyViolation };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.SendAsync(CreateOutboxMessage(), cancellationToken)
        );
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.SendAsync(CreateOutboxMessage(), cancellationToken)
        );

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(2);
    }

    [Test]
    public async Task SendAsync_When_topic_existence_probe_blocks_observes_cancellation(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var gate = new ManualResetEventSlim(false);
        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = ErrorCode.TopicAuthorizationFailed,
            GetMetadataGate = gate,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromMilliseconds(100));

        bool probeReturnedBeforeCancellation;
        try
        {
            _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                transport.SendAsync(CreateOutboxMessage(), cts.Token)
            );
            probeReturnedBeforeCancellation = admin.GetMetadataReturned;
        }
        finally
        {
            gate.Set();
        }

        using (Assert.Multiple())
        {
            _ = await Assert.That(probeReturnedBeforeCancellation).IsFalse();
            _ = await Assert.That(producer.ProducedMessages).IsEmpty();
        }
    }

    [Test]
    public async Task SendAsync_When_topic_creation_is_not_authorized_and_topic_exists_logs_no_warning(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = Mock.Logger<KafkaMessageTransport>();
        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = ErrorCode.TopicAuthorizationFailed,
            TopicExists = true,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders", logger: logger);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(logger.Entries.Count(e => e.LogLevel == LogLevel.Warning)).IsEqualTo(0);
            _ = await Assert.That(admin.GetMetadataCallCount).IsEqualTo(1);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SendAsync_When_topic_creation_is_not_authorized_and_existence_cannot_be_confirmed_logs_one_warning(
        bool throwOnGetMetadata,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = Mock.Logger<KafkaMessageTransport>();
        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient
        {
            BrokerCount = 1,
            CreateTopicsErrorCode = ErrorCode.TopicAuthorizationFailed,
            TopicExists = false,
            ThrowOnGetMetadata = throwOnGetMetadata,
        };
        await using var transport = CreateTransport(producer, admin, topicName: "orders", logger: logger);

        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
        await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

        var warnings = logger.Entries.Where(e => e.LogLevel == LogLevel.Warning).ToList();
        using (Assert.Multiple())
        {
            _ = await Assert.That(warnings.Count).IsEqualTo(1);
            _ = await Assert.That(warnings[0].Message).Contains("'orders'");
            _ = await Assert.That(admin.GetMetadataCallCount).IsEqualTo(1);
            _ = await Assert.That(producer.ProducedMessages.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task SendAsync_Creates_topic_with_custom_partition_count(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true, DefaultPartitionCount = 3 }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreatedTopics.Single().NumPartitions).IsEqualTo(3);
    }

    [Test]
    public async Task SendAsync_Creates_topic_with_custom_replication_factor(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true, DefaultReplicationFactor = 2 }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreatedTopics.Single().ReplicationFactor).IsEqualTo((short)2);
    }

    [Test]
    public async Task SendAsync_Creates_topic_with_custom_retention(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        var retention = TimeSpan.FromHours(24);
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true, MessageRetention = retention }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        var createdTopic = admin.CreatedTopics.Single();
        _ = await Assert.That(createdTopic.Configs).IsNotNull();
        _ = await Assert
            .That(createdTopic.Configs!["retention.ms"])
            .IsEqualTo(((long)retention.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task SendAsync_Creates_topic_without_retention_config_when_not_set(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true, MessageRetention = null }
        );
        var outboxMessage = CreateOutboxMessage();

        await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreatedTopics.Single().Configs).IsNull();
    }

    [Test]
    public async Task SendBatchAsync_AutoCreateTopics_false_Skips_topic_creation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = false }
        );
        var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

        await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(0);
    }

    // INVARIANT: EnsureTopicAsync must forward the caller's CancellationToken instead of ignoring
    // it. A pre-cancelled token must abort the topic-creation round-trip promptly (before it runs
    // to whatever timeout the admin client would otherwise use) rather than letting SendAsync
    // proceed to produce, or otherwise swallowing the cancellation.
    [Test]
    public async Task SendAsync_When_cancellation_already_requested_throws_OperationCanceledException_promptly(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true }
        );
        var outboxMessage = CreateOutboxMessage();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await cts.CancelAsync().ConfigureAwait(false);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => transport.SendAsync(outboxMessage, cts.Token));

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(0);
        _ = await Assert.That(producer.ProducedMessages).IsEmpty();
    }

    [Test]
    public async Task SendBatchAsync_When_cancellation_already_requested_throws_OperationCanceledException_promptly(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(
            producer,
            admin,
            options: new KafkaTransportOptions { AutoCreateTopics = true }
        );
        var messages = new[] { CreateOutboxMessage() };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await cts.CancelAsync().ConfigureAwait(false);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => transport.SendBatchAsync(messages, cts.Token));

        _ = await Assert.That(admin.CreateTopicsCallCount).IsEqualTo(0);
    }

    [Test]
    public async Task Constructor_When_options_is_null_throws_ArgumentNullException()
    {
        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        var resolver = new FixedTopicNameResolver("test-topic");

        _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            Task.FromResult(new KafkaMessageTransport(producer, admin, resolver, null!))
        );
    }

    private static KafkaMessageTransport CreateTransport(
        IProducer<string, string> producer,
        IAdminClient admin,
        string topicName = "test-topic",
        KafkaTransportOptions? options = null,
        ILogger<KafkaMessageTransport>? logger = null
    ) =>
        new(
            producer,
            admin,
            new FixedTopicNameResolver(topicName),
            Options.Create(options ?? new KafkaTransportOptions()),
            logger
        );

    private static OutboxMessage CreateOutboxMessage() =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = typeof(TestKafkaEvent),
            Payload = """{"event":"sample"}""",
            CorrelationId = "corr-123",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            RetryCount = 1,
        };

    private static string GetHeader(Message<string, string> message, string key)
    {
        var header = message.Headers.FirstOrDefault(h => string.Equals(h.Key, key, StringComparison.Ordinal));
        return header is null ? string.Empty : Encoding.UTF8.GetString(header.GetValueBytes());
    }

    private sealed class FixedTopicNameResolver(string topic) : ITopicNameResolver
    {
        public string Resolve(OutboxMessage message) => topic;
    }

    private sealed class DelegateTopicNameResolver(Func<OutboxMessage, string> resolve) : ITopicNameResolver
    {
        public string Resolve(OutboxMessage message) => resolve(message);
    }

    private sealed class FakeProducer : IProducer<string, string>
    {
        public List<string> ProducedTopics { get; } = [];
        public List<Message<string, string>> ProducedMessages { get; } = [];
        public List<Message<string, string>> EnqueuedMessages { get; } = [];
        public int FlushCallCount { get; private set; }
        public Error? ProduceAsyncError { get; init; }
        public Error? DeliveryError { get; init; }
        public Error? ThrowOnProduce { get; init; }
        public ManualResetEventSlim? FlushGate { get; init; }

        public string Name => "fake-producer";
        public Handle Handle => default!;

        public Task<DeliveryResult<string, string>> ProduceAsync(
            string topic,
            Message<string, string> message,
            CancellationToken cancellationToken = default
        )
        {
            if (ProduceAsyncError is not null)
            {
                throw new ProduceException<string, string>(
                    ProduceAsyncError,
                    new DeliveryResult<string, string>
                    {
                        Topic = topic,
                        Message = message,
                        Status = PersistenceStatus.NotPersisted,
                    }
                );
            }

            cancellationToken.ThrowIfCancellationRequested();

            ProducedTopics.Add(topic);
            ProducedMessages.Add(message);
            return Task.FromResult(
                new DeliveryResult<string, string>
                {
                    Topic = topic,
                    Message = message,
                    Status = PersistenceStatus.Persisted,
                }
            );
        }

        public Task<DeliveryResult<string, string>> ProduceAsync(
            TopicPartition topicPartition,
            Message<string, string> message,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public void Produce(
            string topic,
            Message<string, string> message,
            Action<DeliveryReport<string, string>>? deliveryHandler = null
        )
        {
            if (ThrowOnProduce is not null)
            {
                throw new ProduceException<string, string>(
                    ThrowOnProduce,
                    new DeliveryResult<string, string>
                    {
                        Topic = topic,
                        Message = message,
                        Status = PersistenceStatus.NotPersisted,
                    }
                );
            }

            EnqueuedMessages.Add(message);

            if (DeliveryError is not null && deliveryHandler is not null)
            {
                deliveryHandler(
                    new DeliveryReport<string, string>
                    {
                        Topic = topic,
                        Message = message,
                        Status = PersistenceStatus.NotPersisted,
                        Error = DeliveryError,
                    }
                );
            }
        }

        public void Produce(
            TopicPartition topicPartition,
            Message<string, string> message,
            Action<DeliveryReport<string, string>>? deliveryHandler = null
        ) => throw new NotSupportedException();

        public int Flush(TimeSpan timeout)
        {
            FlushCallCount++;
            return 0;
        }

        [SuppressMessage(
            "Usage",
            "NE0009:Method or local function has a CancellationToken parameter but does not check for cancellation at the start of its body",
            Justification = "This fake must record that Flush was invoked before honoring cancellation, so tests can assert the real Confluent.Kafka Flush(ct) contract: the call happens and then observes cancellation, rather than the caller short-circuiting before Flush ever runs."
        )]
        public void Flush(CancellationToken cancellationToken = default)
        {
            FlushCallCount++;
            FlushCancellationTokens.Add(cancellationToken);

            FlushGate?.Wait(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }

        public List<CancellationToken> FlushCancellationTokens { get; } = [];

        public int Poll(TimeSpan timeout) => 0;

        public void InitTransactions(TimeSpan timeout) { }

        public void BeginTransaction() { }

        public void CommitTransaction(TimeSpan timeout) { }

        public void CommitTransaction() { }

        public void AbortTransaction(TimeSpan timeout) { }

        public void AbortTransaction() { }

        public void SendOffsetsToTransaction(
            IEnumerable<TopicPartitionOffset> offsets,
            IConsumerGroupMetadata groupMetadata,
            TimeSpan timeout
        ) => throw new NotSupportedException();

        public int AddBrokers(string brokers) => 0;

        public void SetSaslCredentials(string username, string password) { }

        public void Dispose() { }
    }

    private sealed class FakeAdminClient : IAdminClient
    {
        public int BrokerCount { get; init; }
        public bool ThrowOnGetMetadata { get; init; }
        public int GetMetadataCallCount { get; private set; }
        public List<TopicSpecification> CreatedTopics { get; } = [];
        public int CreateTopicsCallCount { get; private set; }
        public ErrorCode? CreateTopicsErrorCode { get; init; }
        public string? CreateTopicsErrorTopic { get; init; }
        public bool TopicExists { get; init; }
        public Exception? CreateTopicsFailure { get; init; }
        public ManualResetEventSlim? GetMetadataGate { get; init; }
        public bool GetMetadataReturned { get; private set; }

        public string Name => "fake-admin";
        public Handle Handle => default!;

        public Metadata GetMetadata(TimeSpan timeout)
        {
            GetMetadataCallCount++;

            if (ThrowOnGetMetadata)
            {
                throw new KafkaException(new Error(ErrorCode.BrokerNotAvailable));
            }

            var brokers = Enumerable
                .Range(1, BrokerCount)
                .Select(i => new BrokerMetadata(i, "localhost", 9092))
                .ToList();

            return new Metadata(brokers, [], -1, "test-cluster");
        }

        public Metadata GetMetadata(string topic, TimeSpan timeout)
        {
            GetMetadataCallCount++;
            _ = GetMetadataGate?.Wait(TimeSpan.FromSeconds(5));
            GetMetadataReturned = true;

            if (ThrowOnGetMetadata)
            {
                throw new KafkaException(new Error(ErrorCode.BrokerNotAvailable));
            }

            var error = new Error(TopicExists ? ErrorCode.NoError : ErrorCode.UnknownTopicOrPart);
            return new Metadata([], [new TopicMetadata(topic, [], error)], -1, "test-cluster");
        }

        public List<GroupInfo> ListGroups(TimeSpan timeout) => throw new NotSupportedException();

        public GroupInfo ListGroup(string group, TimeSpan timeout) => throw new NotSupportedException();

        public Task CreateTopicsAsync(IEnumerable<TopicSpecification> topics, CreateTopicsOptions? options = null)
        {
            CreateTopicsCallCount++;
            CreatedTopics.AddRange(topics);

            var targeted =
                CreateTopicsErrorTopic is null
                || topics.Any(t => string.Equals(t.Name, CreateTopicsErrorTopic, StringComparison.Ordinal));

            if (targeted && CreateTopicsFailure is not null)
            {
                return Task.FromException(CreateTopicsFailure);
            }

            if (targeted && CreateTopicsErrorCode is { } errorCode)
            {
                return Task.FromException(
                    new CreateTopicsException([
                        .. topics.Select(t => new CreateTopicReport { Topic = t.Name, Error = new Error(errorCode) }),
                    ])
                );
            }

            return Task.CompletedTask;
        }

        public Task DeleteTopicsAsync(IEnumerable<string> topics, DeleteTopicsOptions? options = null) =>
            throw new NotSupportedException();

        public Task CreatePartitionsAsync(
            IEnumerable<PartitionsSpecification> partitionsSpecifications,
            CreatePartitionsOptions? options = null
        ) => throw new NotSupportedException();

        public Task DeleteGroupsAsync(IList<string> groups, DeleteGroupsOptions? options = null) =>
            throw new NotSupportedException();

        public Task AlterConfigsAsync(
            Dictionary<ConfigResource, List<ConfigEntry>> configs,
            AlterConfigsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<List<IncrementalAlterConfigsResult>> IncrementalAlterConfigsAsync(
            Dictionary<ConfigResource, List<ConfigEntry>> configs,
            IncrementalAlterConfigsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<List<DescribeConfigsResult>> DescribeConfigsAsync(
            IEnumerable<ConfigResource> resources,
            DescribeConfigsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<List<DeleteRecordsResult>> DeleteRecordsAsync(
            IEnumerable<TopicPartitionOffset> topicPartitionOffsets,
            DeleteRecordsOptions? options = null
        ) => throw new NotSupportedException();

        public Task CreateAclsAsync(IEnumerable<AclBinding> aclBindings, CreateAclsOptions? options = null) =>
            throw new NotSupportedException();

        public Task<DescribeAclsResult> DescribeAclsAsync(
            AclBindingFilter aclBindingFilter,
            DescribeAclsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<List<DeleteAclsResult>> DeleteAclsAsync(
            IEnumerable<AclBindingFilter> aclBindingFilters,
            DeleteAclsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<DeleteConsumerGroupOffsetsResult> DeleteConsumerGroupOffsetsAsync(
            string group,
            IEnumerable<TopicPartition> partitions,
            DeleteConsumerGroupOffsetsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<List<AlterConsumerGroupOffsetsResult>> AlterConsumerGroupOffsetsAsync(
            IEnumerable<ConsumerGroupTopicPartitionOffsets> groupPartitions,
            AlterConsumerGroupOffsetsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<List<ListConsumerGroupOffsetsResult>> ListConsumerGroupOffsetsAsync(
            IEnumerable<ConsumerGroupTopicPartitions> groupPartitions,
            ListConsumerGroupOffsetsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<ListConsumerGroupsResult> ListConsumerGroupsAsync(ListConsumerGroupsOptions? options = null) =>
            throw new NotSupportedException();

        public Task<DescribeConsumerGroupsResult> DescribeConsumerGroupsAsync(
            IEnumerable<string> groups,
            DescribeConsumerGroupsOptions? options = null
        ) => throw new NotSupportedException();

        public Task<DescribeUserScramCredentialsResult> DescribeUserScramCredentialsAsync(
            IEnumerable<string> users,
            DescribeUserScramCredentialsOptions? options = null
        ) => throw new NotSupportedException();

        public Task AlterUserScramCredentialsAsync(
            IEnumerable<UserScramCredentialAlteration> alterations,
            AlterUserScramCredentialsOptions? options = null
        ) => throw new NotSupportedException();

        public int AddBrokers(string brokers) => 0;

        public void SetSaslCredentials(string username, string password) { }

        public void Dispose() { }
    }

    private sealed record TestKafkaEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    [Test]
    [Arguments(null)]
    [Arguments("cause-1")]
    public async Task SendAsync_forwards_the_CausationId_if_set(
        string? causationId,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var producer = new FakeProducer();
        using var admin = new FakeAdminClient { BrokerCount = 1 };
        await using var transport = CreateTransport(producer, admin);
        var message = CreateOutboxMessage();
        message.CausationId = causationId;

        await transport.SendAsync(message, cancellationToken);

        var header = producer.ProducedMessages.Single().Headers.SingleOrDefault(h => h.Key == "causationId");
        _ = await Assert
            .That(header is null ? null : Encoding.UTF8.GetString(header.GetValueBytes()))
            .IsEqualTo(causationId);
    }
}
