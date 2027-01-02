namespace NetEvolve.Pulse.Tests.Unit.AzureServiceBus;

using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("AzureServiceBus")]
public sealed class AzureServiceBusMessageTransportTests
{
    private const string FakeConnectionString =
        "Endpoint=sb://localhost/;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=Fake=";

    // ── Constructor guards ────────────────────────────────────────────────────

    [Test]
    public async Task Constructor_When_client_is_null_throws_ArgumentNullException()
    {
        var resolver = new FakeTopicNameResolver();
        var options = Options.Create(new AzureServiceBusTransportOptions());

        _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
            Task.FromResult(new AzureServiceBusMessageTransport(null!, resolver, options))
        );
    }

    [Test]
    public async Task Constructor_When_resolver_is_null_throws_ArgumentNullException()
    {
        var client = new ServiceBusClient(FakeConnectionString);
        await using (client.ConfigureAwait(false))
        {
            var options = Options.Create(new AzureServiceBusTransportOptions());

            _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
                Task.FromResult(new AzureServiceBusMessageTransport(client, null!, options))
            );
        }
    }

    [Test]
    public async Task Constructor_When_options_is_null_throws_ArgumentNullException()
    {
        var client = new ServiceBusClient(FakeConnectionString);
        await using (client.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();

            _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
                Task.FromResult(new AzureServiceBusMessageTransport(client, resolver, null!))
            );
        }
    }

    // ── IsHealthyAsync ────────────────────────────────────────────────────────

    [Test]
    public async Task IsHealthyAsync_When_client_not_closed_returns_true(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var client = new ServiceBusClient(FakeConnectionString);
        await using (client.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(client, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var healthy = await transport.IsHealthyAsync(cancellationToken).ConfigureAwait(false);

                _ = await Assert.That(healthy).IsTrue();
            }
        }
    }

    [Test]
    public async Task IsHealthyAsync_When_client_is_closed_returns_false(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Note: DisposeAsync is a no-op (does not dispose injected dependencies).
        // Close the underlying client directly to test the health check.
        var client = new ServiceBusClient(FakeConnectionString);
        var resolver = new FakeTopicNameResolver();
        var options = Options.Create(new AzureServiceBusTransportOptions());

        var transport = new AzureServiceBusMessageTransport(client, resolver, options);
        await using (transport.ConfigureAwait(false))
        {
            await client.DisposeAsync().ConfigureAwait(false);

            var healthy = await transport.IsHealthyAsync(cancellationToken).ConfigureAwait(false);

            _ = await Assert.That(healthy).IsFalse();
        }
    }

    // ── SendAsync null guard ──────────────────────────────────────────────────

    [Test]
    public async Task SendAsync_When_message_is_null_throws_ArgumentNullException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var client = new ServiceBusClient(FakeConnectionString);
        await using (client.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(client, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
                    transport.SendAsync(null!, cancellationToken)
                );
            }
        }
    }

    // ── SendAsync happy path ──────────────────────────────────────────────────

    [Test]
    public async Task SendAsync_Routes_message_to_resolver_topic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var message = CreateOutboxMessage();
                await transport.SendAsync(message, cancellationToken).ConfigureAwait(false);

                _ = await Assert.That(fakeClient.GetSender("orders")).IsNotNull();
                _ = await Assert.That(fakeClient.GetSender("orders")!.SentMessages).HasSingleItem();
            }
        }
    }

    [Test]
    public async Task SendAsync_Maps_required_fields_onto_ServiceBusMessage(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("my-topic");
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var outboxMessage = CreateOutboxMessage();
                await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

                var sent = fakeClient.GetSender("my-topic")!.SentMessages[0];
                using (Assert.Multiple())
                {
                    _ = await Assert.That(sent.ContentType).EqualTo("application/json");
                    _ = await Assert.That(sent.Subject).IsEqualTo(outboxMessage.EventType.ToOutboxEventTypeName());
                    _ = await Assert
                        .That(sent.MessageId)
                        .IsEqualTo(outboxMessage.Id.ToString("D", CultureInfo.InvariantCulture));
                    _ = await Assert.That(sent.CorrelationId).IsEqualTo(outboxMessage.CorrelationId);
                    _ = await Assert.That(sent.Body.ToString()).IsEqualTo(outboxMessage.Payload);
                    _ = await Assert
                        .That(sent.ApplicationProperties["eventType"])
                        .IsEqualTo(outboxMessage.EventType.ToOutboxEventTypeName());
                    _ = await Assert.That(sent.ApplicationProperties["retryCount"]).IsEqualTo(outboxMessage.RetryCount);
                }
            }
        }
    }

    [Test]
    public async Task SendAsync_Maps_optional_ProcessedAt_when_set(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var processedAt = DateTimeOffset.UtcNow;
                var outboxMessage = CreateOutboxMessage();
                outboxMessage.ProcessedAt = processedAt;

                await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

                var sent = fakeClient.GetSender("test-topic")!.SentMessages[0];
                _ = await Assert.That(sent.ApplicationProperties["processedAt"]).IsEqualTo(processedAt);
            }
        }
    }

    [Test]
    public async Task SendAsync_Maps_optional_Error_when_set(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var outboxMessage = CreateOutboxMessage();
                outboxMessage.Error = "Some processing error";

                await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

                var sent = fakeClient.GetSender("test-topic")!.SentMessages[0];
                _ = await Assert.That(sent.ApplicationProperties["error"]).IsEqualTo("Some processing error");
            }
        }
    }

    [Test]
    public async Task SendAsync_Does_not_add_processedAt_property_when_null(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var outboxMessage = CreateOutboxMessage(); // ProcessedAt is null by default

                await transport.SendAsync(outboxMessage, cancellationToken).ConfigureAwait(false);

                var sent = fakeClient.GetSender("test-topic")!.SentMessages[0];
                _ = await Assert.That(sent.ApplicationProperties.ContainsKey("processedAt")).IsFalse();
                _ = await Assert.That(sent.ApplicationProperties.ContainsKey("error")).IsFalse();
            }
        }
    }

    // ── Sender caching ────────────────────────────────────────────────────────

    [Test]
    public async Task SendAsync_Reuses_cached_sender_for_same_topic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
                await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);
                await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

                using (Assert.Multiple())
                {
                    _ = await Assert.That(fakeClient.CreateSenderCalls["orders"]).IsEqualTo(1);
                    _ = await Assert.That(fakeClient.GetSender("orders")!.SentMessages.Count).IsEqualTo(3);
                    _ = await Assert.That(fakeClient.GetSender("orders")!.IsDisposed).IsFalse();
                }
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_Reuses_cached_sender_across_invocations(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                await transport
                    .SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
                    .ConfigureAwait(false);
                await transport.SendBatchAsync([CreateOutboxMessage()], cancellationToken).ConfigureAwait(false);

                using (Assert.Multiple())
                {
                    _ = await Assert.That(fakeClient.CreateSenderCalls["orders"]).IsEqualTo(1);
                    _ = await Assert.That(fakeClient.GetSender("orders")!.BatchedMessages.Count).IsEqualTo(2);
                    _ = await Assert.That(fakeClient.GetSender("orders")!.IsDisposed).IsFalse();
                }
            }
        }
    }

    [Test]
    public async Task DisposeAsync_Disposes_cached_senders(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await transport.SendAsync(CreateOutboxMessage(), cancellationToken).ConfigureAwait(false);

            await transport.DisposeAsync().ConfigureAwait(false);

            _ = await Assert.That(fakeClient.GetSender("orders")!.IsDisposed).IsTrue();
        }
    }

    // ── SendBatchAsync null/empty guards ──────────────────────────────────────

    [Test]
    public async Task SendBatchAsync_When_messages_is_null_throws_ArgumentNullException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var client = new ServiceBusClient(FakeConnectionString);
        await using (client.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(client, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                _ = await Assert.ThrowsAsync<ArgumentNullException>(() =>
                    transport.SendBatchAsync(null!, cancellationToken)
                );
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_When_messages_is_empty_does_not_throw(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var client = new ServiceBusClient(FakeConnectionString);
        await using (client.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions());

            var transport = new AzureServiceBusMessageTransport(client, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                await transport.SendBatchAsync([], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // ── SendBatchAsync – batching disabled ────────────────────────────────────

    [Test]
    public async Task SendBatchAsync_BatchingDisabled_Sends_each_message_individually(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("queue1");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = false });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage(), CreateOutboxMessage() };
                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                var sender = fakeClient.GetSender("queue1")!;
                _ = await Assert.That(sender.SentMessages.Count).IsEqualTo(3);
                _ = await Assert.That(sender.BatchedMessages.Count).IsEqualTo(0);
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingDisabled_Groups_messages_by_topic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new TopicPerEventTypeResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = false });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[]
                {
                    CreateOutboxMessage(typeof(TopicAEvent)),
                    CreateOutboxMessage(typeof(TopicAEvent)),
                    CreateOutboxMessage(typeof(TopicBEvent)),
                };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                _ = await Assert.That(fakeClient.GetSender(nameof(TopicAEvent))!.SentMessages.Count).IsEqualTo(2);
                _ = await Assert.That(fakeClient.GetSender(nameof(TopicBEvent))!.SentMessages.Count).IsEqualTo(1);
            }
        }
    }

    // ── SendBatchAsync – batching enabled ─────────────────────────────────────

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Sends_messages_as_batch(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };
                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                var sender = fakeClient.GetSender("orders")!;
                _ = await Assert.That(sender.SentMessages.Count).IsEqualTo(0);
                _ = await Assert.That(sender.BatchedMessages.Count).IsEqualTo(1);
                _ = await Assert.That(sender.BatchedMessages[0].Count).IsEqualTo(2);
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Groups_messages_by_topic(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new TopicPerEventTypeResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[]
                {
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(BetaEvent)),
                };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                _ = await Assert.That(fakeClient.GetSender(nameof(AlphaEvent))!.BatchedMessages[0].Count).IsEqualTo(2);
                _ = await Assert.That(fakeClient.GetSender(nameof(BetaEvent))!.BatchedMessages[0].Count).IsEqualTo(1);
            }
        }
    }

    // ── SendBatchAsync – batch size chunking ──────────────────────────────────

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Splits_group_into_size_limited_batches(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient { MaxMessagesPerBatch = 2 };
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[]
                {
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                var sender = fakeClient.GetSender("orders")!;
                var sentIds = string.Join(
                    ",",
                    sender.BatchedMessages.SelectMany(batch => batch).Select(m => m.MessageId)
                );
                var expectedIds = string.Join(
                    ",",
                    messages.Select(m => m.Id.ToString("D", CultureInfo.InvariantCulture))
                );

                using (Assert.Multiple())
                {
                    _ = await Assert.That(sender.BatchedMessages.Count).IsEqualTo(3);
                    _ = await Assert.That(sender.BatchedMessages[0].Count).IsEqualTo(2);
                    _ = await Assert.That(sender.BatchedMessages[1].Count).IsEqualTo(2);
                    _ = await Assert.That(sender.BatchedMessages[2].Count).IsEqualTo(1);
                    _ = await Assert.That(sentIds).IsEqualTo(expectedIds);
                }
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_When_single_message_exceeds_batch_size_throws(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var oversized = CreateOutboxMessage();
        var fakeClient = new FakeServiceBusClient();
        _ = fakeClient.RejectedMessageIds.Add(oversized.Id.ToString("D", CultureInfo.InvariantCulture));
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[] { CreateOutboxMessage(), oversized };

                var exception = await Assert.ThrowsAsync<ServiceBusException>(() =>
                    transport.SendBatchAsync(messages, cancellationToken)
                );

                _ = await Assert.That(exception!.Reason).IsEqualTo(ServiceBusFailureReason.MessageSizeExceeded);
            }
        }
    }

    // ── SendBatchAsync – atomicity / error-propagation invariants ─────────────

    // INVARIANT: When batching is enabled and the underlying SendMessagesAsync fails,
    // SendBatchAsync must propagate the exception so the outbox processor can mark
    // the messages as failed and retry. Silent partial success is unacceptable.
    [Test]
    public async Task SendBatchAsync_BatchingEnabled_When_sender_fails_propagates_exception(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        fakeClient.FailuresByTopic["bad-topic"] = new ServiceBusException(
            "broker unavailable",
            ServiceBusFailureReason.ServiceCommunicationProblem
        );
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("bad-topic");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage() };

                _ = await Assert.ThrowsAsync<ServiceBusException>(() =>
                    transport.SendBatchAsync(messages, cancellationToken)
                );
            }
        }
    }

    // INVARIANT: When batching is disabled and SendMessageAsync fails mid-group,
    // SendBatchAsync must abort and propagate. The outbox processor relies on this
    // signal to drive its retry/dead-letter logic.
    [Test]
    public async Task SendBatchAsync_BatchingDisabled_When_send_fails_propagates_exception(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        fakeClient.FailuresByTopic["bad-topic"] = new ServiceBusException(
            "transient",
            ServiceBusFailureReason.ServiceCommunicationProblem
        );
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("bad-topic");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = false });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage(), CreateOutboxMessage() };

                _ = await Assert.ThrowsAsync<ServiceBusException>(() =>
                    transport.SendBatchAsync(messages, cancellationToken)
                );
            }
        }
    }

    // INVARIANT (Q07 verification): a batch targeting a single topic must be delivered
    // through one SendMessagesAsync call (atomic-per-partition in the SDK). Mixed-topic
    // batches are split per topic, so cross-topic atomicity is intentionally NOT promised.
    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Cross_topic_batch_uses_one_send_per_topic_group(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new TopicPerEventTypeResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[]
                {
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(BetaEvent)),
                    CreateOutboxMessage(typeof(BetaEvent)),
                };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                // Each topic must receive exactly one SendMessagesAsync call (one atomic batch).
                _ = await Assert.That(fakeClient.GetSender(nameof(AlphaEvent))!.BatchedMessages.Count).IsEqualTo(1);
                _ = await Assert.That(fakeClient.GetSender(nameof(BetaEvent))!.BatchedMessages.Count).IsEqualTo(1);
            }
        }
    }

    // ── SendBatchAsync – partitioned entities with duplicate detection ────────

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Partitioned_entity_delivers_every_message_with_own_MessageId(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient { RejectMultiMessageBatches = true };
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[] { CreateOutboxMessage(), CreateOutboxMessage(), CreateOutboxMessage() };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                var sender = fakeClient.GetSender("orders")!;
                _ = await Assert.That(sender.BatchedMessages.Count).IsEqualTo(0);
                _ = await Assert
                    .That(sender.SentMessages.Select(m => m.MessageId).ToArray())
                    .IsEquivalentTo(messages.Select(m => m.Id.ToString("D", CultureInfo.InvariantCulture)).ToArray());
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Partitioned_entity_sends_remaining_chunks_individually(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient { RejectMultiMessageBatches = true, MaxMessagesPerBatch = 2 };
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[]
                {
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                    CreateOutboxMessage(),
                };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                var sender = fakeClient.GetSender("orders")!;
                _ = await Assert.That(sender.RejectedBatchCount).IsEqualTo(1);
                _ = await Assert
                    .That(sender.SentMessages.Select(m => m.MessageId).ToArray())
                    .IsEquivalentTo(messages.Select(m => m.Id.ToString("D", CultureInfo.InvariantCulture)).ToArray());
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Partitioned_entity_skips_batch_attempt_on_later_calls(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient { RejectMultiMessageBatches = true };
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                await transport
                    .SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
                    .ConfigureAwait(false);
                await transport
                    .SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
                    .ConfigureAwait(false);

                var sender = fakeClient.GetSender("orders")!;
                _ = await Assert.That(sender.RejectedBatchCount).IsEqualTo(1);
                _ = await Assert.That(sender.SentMessages.Count).IsEqualTo(4);
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Partitioned_entity_keeps_batching_other_topics(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        _ = fakeClient.RejectMultiMessageBatchesByTopic.Add(nameof(AlphaEvent));
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new TopicPerEventTypeResolver();
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                var messages = new[]
                {
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(AlphaEvent)),
                    CreateOutboxMessage(typeof(BetaEvent)),
                    CreateOutboxMessage(typeof(BetaEvent)),
                };

                await transport.SendBatchAsync(messages, cancellationToken).ConfigureAwait(false);

                _ = await Assert.That(fakeClient.GetSender(nameof(AlphaEvent))!.SentMessages.Count).IsEqualTo(2);
                _ = await Assert.That(fakeClient.GetSender(nameof(BetaEvent))!.BatchedMessages.Count).IsEqualTo(1);
                _ = await Assert.That(fakeClient.GetSender(nameof(BetaEvent))!.SentMessages.Count).IsEqualTo(0);
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Partitioned_entity_single_message_is_sent_as_batch(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient { RejectMultiMessageBatches = true };
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                await transport.SendBatchAsync([CreateOutboxMessage()], cancellationToken).ConfigureAwait(false);

                var sender = fakeClient.GetSender("orders")!;
                _ = await Assert.That(sender.BatchedMessages.Count).IsEqualTo(1);
                _ = await Assert.That(sender.SentMessages.Count).IsEqualTo(0);
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_Partitioned_entity_when_individual_send_fails_propagates_exception(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient
        {
            RejectMultiMessageBatches = true,
            SingleSendFailure = new ServiceBusException(
                "broker unavailable",
                ServiceBusFailureReason.ServiceCommunicationProblem
            ),
        };
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                _ = await Assert.ThrowsAsync<ServiceBusException>(() =>
                    transport.SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
                );
            }
        }
    }

    [Test]
    public async Task SendBatchAsync_BatchingEnabled_When_sender_is_disposed_propagates_ObjectDisposedException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fakeClient = new FakeServiceBusClient();
        fakeClient.FailuresByTopic["orders"] = new ObjectDisposedException(nameof(ServiceBusSender));
        await using (fakeClient.ConfigureAwait(false))
        {
            var resolver = new FakeTopicNameResolver("orders");
            var options = Options.Create(new AzureServiceBusTransportOptions { EnableBatching = true });

            var transport = new AzureServiceBusMessageTransport(fakeClient, resolver, options);
            await using (transport.ConfigureAwait(false))
            {
                _ = await Assert.ThrowsAsync<ObjectDisposedException>(() =>
                    transport.SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
                );

                var sender = fakeClient.GetSender("orders")!;
                sender.FailureToRaise = null;

                await transport
                    .SendBatchAsync([CreateOutboxMessage(), CreateOutboxMessage()], cancellationToken)
                    .ConfigureAwait(false);

                using (Assert.Multiple())
                {
                    _ = await Assert.That(sender.BatchedMessages.Count).IsEqualTo(1);
                    _ = await Assert.That(sender.SentMessages.Count).IsEqualTo(0);
                }
            }
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static OutboxMessage CreateOutboxMessage(Type? eventType = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = eventType ?? typeof(TestOutboxEvent),
            Payload = """{"data":"test"}""",
            CorrelationId = "corr-123",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            RetryCount = 0,
        };

    // ── Fakes ─────────────────────────────────────────────────────────────────

    private sealed class FakeTopicNameResolver : ITopicNameResolver
    {
        private readonly string _topicName;

        public FakeTopicNameResolver(string topicName = "test-topic") => _topicName = topicName;

        public string Resolve(OutboxMessage message) => _topicName;
    }

    private sealed class TopicPerEventTypeResolver : ITopicNameResolver
    {
        public string Resolve(OutboxMessage message) => message.EventType.Name;
    }

    private sealed record TestOutboxEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record TopicAEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record TopicBEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record AlphaEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record BetaEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class FakeServiceBusClient : ServiceBusClient
    {
        private readonly Dictionary<string, FakeServiceBusSender> _senders = new(StringComparer.Ordinal);

        public Dictionary<string, Exception> FailuresByTopic { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> CreateSenderCalls { get; } = new(StringComparer.Ordinal);

        public HashSet<string> RejectedMessageIds { get; } = new(StringComparer.Ordinal);

        public int MaxMessagesPerBatch { get; init; } = int.MaxValue;

        public bool RejectMultiMessageBatches { get; init; }

        public HashSet<string> RejectMultiMessageBatchesByTopic { get; } = new(StringComparer.Ordinal);

        public Exception? SingleSendFailure { get; init; }

        public FakeServiceBusSender? GetSender(string name) => _senders.TryGetValue(name, out var s) ? s : null;

        public override ServiceBusSender CreateSender(string queueOrTopicName)
        {
            CreateSenderCalls[queueOrTopicName] = CreateSenderCalls.TryGetValue(queueOrTopicName, out var count)
                ? count + 1
                : 1;
            var sender = new FakeServiceBusSender
            {
                MaxMessagesPerBatch = MaxMessagesPerBatch,
                RejectedMessageIds = RejectedMessageIds,
                RejectMultiMessageBatches =
                    RejectMultiMessageBatches || RejectMultiMessageBatchesByTopic.Contains(queueOrTopicName),
                SingleSendFailure = SingleSendFailure,
            };
            if (FailuresByTopic.TryGetValue(queueOrTopicName, out var failure))
            {
                sender.FailureToRaise = failure;
            }
            _senders[queueOrTopicName] = sender;
            return sender;
        }

        // No real connection to dispose – suppress base call to avoid NullReferenceException.
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Reliability",
            "CA2215",
            Justification = "Test fake with no underlying transport; calling base would throw NullReferenceException."
        )]
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeServiceBusSender : ServiceBusSender
    {
        private readonly Dictionary<ServiceBusMessageBatch, List<ServiceBusMessage>> _batchStores = [];

        public List<ServiceBusMessage> SentMessages { get; } = [];
        public List<IReadOnlyList<ServiceBusMessage>> BatchedMessages { get; } = [];

        public Exception? FailureToRaise { get; set; }

        public bool IsDisposed { get; private set; }

        public int MaxMessagesPerBatch { get; init; } = int.MaxValue;

        public HashSet<string> RejectedMessageIds { get; init; } = new(StringComparer.Ordinal);

        // Simulates a partitioned entity with duplicate detection: each message carries its own MessageId,
        // which is the effective partition key, so the service rejects every batch with more than one message.
        public bool RejectMultiMessageBatches { get; init; }

        public int RejectedBatchCount { get; private set; }

        public Exception? SingleSendFailure { get; init; }

        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (FailureToRaise is not null)
            {
                return Task.FromException(FailureToRaise);
            }
            if (SingleSendFailure is not null)
            {
                return Task.FromException(SingleSendFailure);
            }
            SentMessages.Add(message);
            return Task.CompletedTask;
        }

        public override Task SendMessagesAsync(
            IEnumerable<ServiceBusMessage> messages,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (FailureToRaise is not null)
            {
                return Task.FromException(FailureToRaise);
            }
            BatchedMessages.Add([.. messages]);
            return Task.CompletedTask;
        }

        public override Task SendMessagesAsync(
            ServiceBusMessageBatch messageBatch,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (FailureToRaise is not null)
            {
                return Task.FromException(FailureToRaise);
            }
            if (RejectMultiMessageBatches && messageBatch.Count > 1)
            {
                RejectedBatchCount++;
                return Task.FromException(
                    new InvalidOperationException(
                        "Batching brokered messages with distinct SessionId, PartitionKey, or MessageId is not supported for an entity with partitioning and duplicate detection enabled."
                    )
                );
            }
            BatchedMessages.Add([.. _batchStores[messageBatch]]);
            return Task.CompletedTask;
        }

        public override ValueTask<ServiceBusMessageBatch> CreateMessageBatchAsync(
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            var store = new List<ServiceBusMessage>();
            var batch = ServiceBusModelFactory.ServiceBusMessageBatch(
                batchSizeBytes: 0,
                batchMessageStore: store,
                tryAddCallback: message =>
                    store.Count < MaxMessagesPerBatch && !RejectedMessageIds.Contains(message.MessageId)
            );
            _batchStores[batch] = store;
            return ValueTask.FromResult(batch);
        }

        // No real connection to dispose – suppress base call to avoid NullReferenceException.
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Reliability",
            "CA2215",
            Justification = "Test fake with no underlying transport; calling base would throw NullReferenceException."
        )]
        public override ValueTask DisposeAsync()
        {
            IsDisposed = true;
            return ValueTask.CompletedTask;
        }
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

        await using var client = new FakeServiceBusClient();
        await using var transport = new AzureServiceBusMessageTransport(
            client,
            new FakeTopicNameResolver("my-topic"),
            Options.Create(new AzureServiceBusTransportOptions())
        );
        var message = CreateOutboxMessage();
        message.CausationId = causationId;

        await transport.SendAsync(message, cancellationToken);

        var properties = client.GetSender("my-topic")!.SentMessages[0].ApplicationProperties;
        _ = await Assert
            .That(properties.TryGetValue("causationId", out var value) ? value : null)
            .IsEqualTo(causationId);
    }
}
