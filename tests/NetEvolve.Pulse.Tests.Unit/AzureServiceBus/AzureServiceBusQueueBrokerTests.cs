namespace NetEvolve.Pulse.Tests.Unit.AzureServiceBus;

using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("AzureServiceBus")]
[Timeout(60_000)]
public sealed class AzureServiceBusQueueBrokerTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _time = new(Now);

    private sealed record Job(int Id);

    [Test]
    public async Task UseAzureServiceBus_Registers_the_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(new InvalidOperationException("no sessions"));
        var services = new ServiceCollection();
        _ = services
            .AddLogging()
            .AddSingleton<ServiceBusClient>(client)
            .AddPulse(x => x.AddQueue<Job>(o => o.UseAzureServiceBus(b => b.QueueName = "jobs")));
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        await provider.GetRequiredService<IQueueHandler<Job>>().EnqueueAsync(new Job(1), null, cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString(client.Sender.Sent.Single().Body)).IsEqualTo("""{"Id":1}""");
    }

    [Test]
    [Arguments("Outer+Job")]
    [Arguments("Jobs`1[System.Int32]")]
    public async Task InitializeAsync_Name_that_Service_Bus_rejects_throws(
        string queueName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client, queueName: queueName);

        var exception = await Assert
            .That(() => broker.InitializeAsync(cancellationToken))
            .Throws<InvalidOperationException>();

        _ = await Assert.That(exception!.Message).Contains(nameof(QueueBrokerOptions.QueueName));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InitializeAsync_Matching_queue_succeeds(bool strictOrder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        if (!strictOrder)
        {
            client.AcceptFailures.Enqueue(new InvalidOperationException("no sessions"));
        }

        await using var broker = Create(client, strictOrder, "Name.space/jobs_1-a");

        await broker.InitializeAsync(cancellationToken);

        // The probe must not take the session of the consumers.
        _ = await Assert.That(client.Accepted.Single()).IsNotEqualTo(AzureServiceBusQueueBroker.SessionId);
        _ = await Assert.That(client.Session.Disposed).IsEqualTo(strictOrder);
    }

    [Test]
    public async Task InitializeAsync_Session_held_by_another_probe_counts_as_session_queue(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.SessionCannotBeLocked));
        await using var broker = Create(client, strictOrder: true);

        await broker.InitializeAsync(cancellationToken);

        _ = await Assert.That(client.Accepted.Count).IsEqualTo(1);
    }

    [Test]
    public async Task InitializeAsync_Strict_order_without_sessions_throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(new InvalidOperationException("no sessions"));
        await using var broker = Create(client, strictOrder: true);

        var exception = await Assert
            .That(() => broker.InitializeAsync(cancellationToken))
            .Throws<NotSupportedException>();

        _ = await Assert.That(exception!.Message).Contains("does not require sessions");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InitializeAsync_Sessions_without_strict_order_throws(
        bool held,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        if (held)
        {
            client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.SessionCannotBeLocked));
        }

        await using var broker = Create(client);

        var exception = await Assert
            .That(() => broker.InitializeAsync(cancellationToken))
            .Throws<NotSupportedException>();

        _ = await Assert.That(exception!.Message).Contains(nameof(QueueBrokerOptions.StrictOrder));
    }

    [Test]
    public async Task InitializeAsync_Missing_queue_throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.MessagingEntityNotFound));
        await using var broker = Create(client);

        var exception = await Assert
            .That(() => broker.InitializeAsync(cancellationToken))
            .Throws<InvalidOperationException>();

        _ = await Assert.That(exception!.Message).Contains("'jobs' does not exist");
    }

    [Test]
    public async Task InitializeAsync_Without_the_Listen_claim_succeeds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(new UnauthorizedAccessException("Listen claim required"));
        await using var broker = Create(client, strictOrder: true);

        await broker.InitializeAsync(cancellationToken);

        _ = await Assert.That(client.Accepted.Count).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task SendAsync_Sets_session_and_due_time(bool strictOrder, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        var broker = Create(client, strictOrder);

        await broker.SendAsync(new byte[] { 1 }, null, cancellationToken);
        await broker.SendAsync(new byte[] { 2 }, Now.AddHours(1), cancellationToken);
        await broker.DisposeAsync();

        var sent = client.Sender.Sent.ToArray();
        _ = await Assert.That(sent[0].SessionId).IsEqualTo(strictOrder ? AzureServiceBusQueueBroker.SessionId : null);
        _ = await Assert.That(sent[0].ContentType).IsEqualTo("application/json");
        _ = await Assert.That(sent[0].ScheduledEnqueueTime).IsEqualTo(default(DateTimeOffset));
        _ = await Assert.That(sent[1].ScheduledEnqueueTime).IsEqualTo(Now.AddHours(1));
        _ = await Assert.That(client.SendersCreated).IsEqualTo(1);
        _ = await Assert.That(client.Sender.Disposed).IsTrue();
    }

    [Test]
    public async Task CreateReceiverAsync_Strict_order_waits_for_the_session(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.SessionCannotBeLocked));
        client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.ServiceTimeout));
        await using var broker = Create(client, strictOrder: true);

        var creating = broker.CreateReceiverAsync(cancellationToken);
        while (!creating.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(1, cancellationToken);
        }

        await using var receiver = await creating;
        _ = await Assert.That(client.Accepted.Count).IsEqualTo(3);
        _ = await Assert.That(client.Accepted.Distinct().Single()).IsEqualTo(AzureServiceBusQueueBroker.SessionId);
    }

    [Test]
    public async Task Receiver_settles_messages(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        client.Receiver.Deliver(Message("1"), null, Message("2"), Message("3"), Message("4"));
        var receiver = await broker.CreateReceiverAsync(cancellationToken);

        await receiver.CompleteAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);
        await receiver.DeadLetterAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);
        await receiver.AbandonAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);
        _ = await receiver.ReceiveAsync(cancellationToken);
        await receiver.DisposeAsync();
        await receiver.DisposeAsync();

        // Disposing returns what is still unsettled.
        _ = await Assert.That(client.Receiver.Entries).IsEqualTo("complete:1 dead-letter:2 abandon:3 abandon:4 closed");
    }

    [Test]
    public async Task Receiver_keeps_a_canceled_receive_for_the_next_call(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        using var cancellation = new CancellationTokenSource();

        var canceled = receiver.ReceiveAsync(cancellation.Token).AsTask();
        await cancellation.CancelAsync();
        _ = await Task.WhenAny(canceled);
        _ = await Assert.That(canceled.IsCanceled).IsTrue();
        client.Receiver.Deliver(Message("1"));
        var message = await receiver.ReceiveAsync(cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString(message.Body.Span)).IsEqualTo("1");
        _ = await Assert.That(client.Receiver.Receives).IsEqualTo(1);
    }

    [Test]
    public async Task Receiver_returns_a_message_that_arrives_after_a_canceled_receive(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        var receiver = await broker.CreateReceiverAsync(cancellationToken);
        using var cancellation = new CancellationTokenSource();
        var canceled = receiver.ReceiveAsync(cancellation.Token).AsTask();
        await cancellation.CancelAsync();
        _ = await Task.WhenAny(canceled);
        _ = await Assert.That(canceled.IsCanceled).IsTrue();
        client.Receiver.Deliver(Message("1"));

        await receiver.DisposeAsync();

        _ = await Assert.That(client.Receiver.Entries).IsEqualTo("abandon:1 closed");
    }

    [Test]
    public async Task Receiver_disposal_ends_a_pending_receive(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        var receiver = await broker.CreateReceiverAsync(cancellationToken);
        var pending = receiver.ReceiveAsync(cancellationToken).AsTask();

        await receiver.DisposeAsync();

        _ = await Task.WhenAny(pending);
        _ = await Assert.That(pending.IsCanceled).IsTrue();
    }

    [Test]
    public async Task Receiver_reports_a_failed_receive_and_receives_again(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        client.Receiver.ReceiveFailure = new IOException("gone");

        _ = await Assert.That(async () => await receiver.ReceiveAsync(cancellationToken)).Throws<IOException>();
        client.Receiver.Deliver(Message("1"));
        var message = await receiver.ReceiveAsync(cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString(message.Body.Span)).IsEqualTo("1");
    }

    [Test]
    public async Task Receiver_disposal_tolerates_a_lost_lock(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        var receiver = await broker.CreateReceiverAsync(cancellationToken);
        client.Receiver.Deliver(Message("1"));
        _ = await receiver.ReceiveAsync(cancellationToken);
        client.Receiver.AbandonFailure = Failure(ServiceBusFailureReason.MessageLockLost);

        await receiver.DisposeAsync();

        _ = await Assert.That(client.Receiver.Entries).IsEqualTo("abandon:1 closed");
    }

    [Test]
    public async Task Receiver_renews_the_message_lock_until_the_message_is_settled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        client.Receiver.Time = _time;
        client.Receiver.Deliver(Message("1"));
        var message = await receiver.ReceiveAsync(cancellationToken);

        await AdvanceUntilAsync(() => client.Receiver.Renewals >= 3, cancellationToken);
        await receiver.CompleteAsync(message, cancellationToken);
        var renewals = client.Receiver.Renewals;
        _time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50, cancellationToken);

        _ = await Assert.That(client.Receiver.Renewals).IsEqualTo(renewals);
    }

    [Test]
    public async Task Receiver_retries_a_transient_renewal_failure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        client.Receiver.Time = _time;
        client.Receiver.RenewFailures.Enqueue(Failure(ServiceBusFailureReason.ServiceBusy, isTransient: true));
        client.Receiver.Deliver(Message("1"));
        _ = await receiver.ReceiveAsync(cancellationToken);

        await AdvanceUntilAsync(() => client.Receiver.Renewals >= 2, cancellationToken);

        _ = await Assert.That(client.Receiver.RenewFailures.IsEmpty).IsTrue();
    }

    [Test]
    public async Task Receiver_stops_renewing_a_lost_lock(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        await using var broker = Create(client);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        client.Receiver.Time = _time;
        client.Receiver.RenewFailures.Enqueue(Failure(ServiceBusFailureReason.MessageLockLost));
        client.Receiver.Deliver(Message("1"));
        _ = await receiver.ReceiveAsync(cancellationToken);

        await AdvanceUntilAsync(() => client.Receiver.Renewals >= 1, cancellationToken);
        _time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50, cancellationToken);

        _ = await Assert.That(client.Receiver.Renewals).IsEqualTo(1);
    }

    [Test]
    public async Task Receiver_of_a_session_renews_the_session_lock(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.Session.Time = _time;
        await using var broker = Create(client, strictOrder: true);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        client.Session.Deliver(Message("1"));
        var message = await receiver.ReceiveAsync(cancellationToken);

        // The session lock covers the messages, and it is kept while the receiver is idle.
        await receiver.CompleteAsync(message, cancellationToken);
        await AdvanceUntilAsync(() => client.Session.Renewals >= 3, cancellationToken);
        await receiver.DisposeAsync();

        _ = await Assert.That(client.Session.Entries).IsEqualTo("complete:1 closed");
    }

    [Test]
    public async Task UseAzureServiceBus_Without_configuration_registers_the_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        var services = new ServiceCollection();
        _ = services
            .AddLogging()
            .AddSingleton<ServiceBusClient>(client)
            .AddPulse(x => x.AddQueue<Job>(o => o.UseAzureServiceBus()));
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        _ = await Assert.That(provider.GetRequiredService<IQueueHandler<Job>>()).IsNotNull();
    }

    [Test]
    public async Task UseAzureServiceBus_Supports_strict_order_and_delay(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        var services = new ServiceCollection();
        _ = services
            .AddLogging()
            .AddSingleton<ServiceBusClient>(client)
            .AddPulse(x =>
                x.AddQueue<Job>(o =>
                    o.UseAzureServiceBus(b =>
                    {
                        b.StrictOrder = true;
                        b.UseDelay = true;
                    })
                )
            );
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        _ = await Assert.That(provider.GetRequiredService<IQueueHandler<Job>>()).IsNotNull();
    }

    [Test]
    public async Task Failures_that_say_nothing_about_the_queue_are_passed_on(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var client = new FakeClient();
        client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.ServiceCommunicationProblem));
        client.AcceptFailures.Enqueue(Failure(ServiceBusFailureReason.ServiceCommunicationProblem));
        await using var broker = Create(client, strictOrder: true);

        _ = await Assert.That(() => broker.InitializeAsync(cancellationToken)).Throws<ServiceBusException>();
        _ = await Assert.That(() => broker.CreateReceiverAsync(cancellationToken)).Throws<ServiceBusException>();
    }

    private AzureServiceBusQueueBroker Create(FakeClient client, bool strictOrder = false, string queueName = "jobs") =>
        new(client, queueName, strictOrder, _time);

    private async Task AdvanceUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (!condition())
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1, cancellationToken);
        }
    }

    private static ServiceBusException Failure(ServiceBusFailureReason reason, bool isTransient = false) =>
        new(isTransient, "failure", reason: reason);

    private static ServiceBusReceivedMessage Message(string body) =>
        ServiceBusModelFactory.ServiceBusReceivedMessage(new BinaryData(body), lockedUntil: Now.AddSeconds(30));

    private sealed class FakeClient : ServiceBusClient
    {
        public FakeSender Sender { get; } = new();

        public FakeReceiver Receiver { get; } = new();

        public FakeSessionReceiver Session { get; } = new();

        public int SendersCreated { get; private set; }

        public ConcurrentQueue<Exception> AcceptFailures { get; } = new();

        public List<string> Accepted { get; } = [];

        public override ServiceBusSender CreateSender(string queueOrTopicName)
        {
            SendersCreated++;
            return Sender;
        }

        public override ServiceBusReceiver CreateReceiver(string queueName, ServiceBusReceiverOptions options) =>
            Receiver;

        public override Task<ServiceBusSessionReceiver> AcceptSessionAsync(
            string queueName,
            string sessionId,
            ServiceBusSessionReceiverOptions? options = null,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            Accepted.Add(sessionId);
            return AcceptFailures.TryDequeue(out var failure)
                ? Task.FromException<ServiceBusSessionReceiver>(failure)
                : Task.FromResult<ServiceBusSessionReceiver>(Session);
        }

        // No real connection to dispose – suppress base call to avoid NullReferenceException.
        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Reliability",
            "CA2215",
            Justification = "Test fake with no underlying transport; calling base would throw NullReferenceException."
        )]
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeSender : ServiceBusSender
    {
        public ConcurrentQueue<ServiceBusMessage> Sent { get; } = new();

        public bool Disposed { get; private set; }

        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Sent.Enqueue(message);
            return Task.CompletedTask;
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage(
            "Reliability",
            "CA2215",
            Justification = "Test fake with no underlying transport; calling base would throw NullReferenceException."
        )]
        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    // What both kinds of receivers record.
    private sealed class Recorder
    {
        private readonly Channel<ServiceBusReceivedMessage?> _messages =
            Channel.CreateUnbounded<ServiceBusReceivedMessage?>();
        private readonly ConcurrentQueue<string> _log = new();
        private int _renewals;
        private int _receives;

        public string Entries => string.Join(' ', _log);

        public int Renewals => Volatile.Read(ref _renewals);

        public int Receives => _receives;

        public Exception? ReceiveFailure { get; set; }

        public Exception? AbandonFailure { get; set; }

        public ConcurrentQueue<Exception> RenewFailures { get; } = new();

        public void Deliver(params ServiceBusReceivedMessage?[] messages)
        {
            foreach (var message in messages)
            {
                _ = _messages.Writer.TryWrite(message);
            }
        }

        public async Task<ServiceBusReceivedMessage?> ReceiveAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _receives++;
            if (ReceiveFailure is { } failure)
            {
                ReceiveFailure = null;
                throw failure;
            }

            return await _messages.Reader.ReadAsync(cancellationToken);
        }

        public Task Settle(string kind, ServiceBusReceivedMessage message)
        {
            _log.Enqueue($"{kind}:{message.Body}");
            return kind == "abandon" && AbandonFailure is { } failure
                ? Task.FromException(failure)
                : Task.CompletedTask;
        }

        public Task Renew()
        {
            _ = Interlocked.Increment(ref _renewals);
            return RenewFailures.TryDequeue(out var failure) ? Task.FromException(failure) : Task.CompletedTask;
        }

        public void Close() => _log.Enqueue("closed");
    }

#pragma warning disable CA2215 // Test fakes with no underlying transport.
    private sealed class FakeReceiver : ServiceBusReceiver
    {
        private readonly Recorder _recorder = new();

        public FakeTimeProvider? Time { get; set; }

        public string Entries => _recorder.Entries;

        public int Renewals => _recorder.Renewals;

        public int Receives => _recorder.Receives;

        public Exception? ReceiveFailure
        {
            set => _recorder.ReceiveFailure = value;
        }

        public Exception? AbandonFailure
        {
            set => _recorder.AbandonFailure = value;
        }

        public ConcurrentQueue<Exception> RenewFailures => _recorder.RenewFailures;

        public void Deliver(params ServiceBusReceivedMessage?[] messages) => _recorder.Deliver(messages);

        public override Task<ServiceBusReceivedMessage> ReceiveMessageAsync(
            TimeSpan? maxWaitTime = null,
            CancellationToken cancellationToken = default
        ) => _recorder.ReceiveAsync(cancellationToken)!;

        public override Task CompleteMessageAsync(
            ServiceBusReceivedMessage message,
            CancellationToken cancellationToken = default
        ) => _recorder.Settle("complete", message);

        public override Task AbandonMessageAsync(
            ServiceBusReceivedMessage message,
            IDictionary<string, object>? propertiesToModify = null,
            CancellationToken cancellationToken = default
        ) => _recorder.Settle("abandon", message);

        public override Task DeadLetterMessageAsync(
            ServiceBusReceivedMessage message,
            IDictionary<string, object>? propertiesToModify = null,
            CancellationToken cancellationToken = default
        ) => _recorder.Settle("dead-letter", message);

        public override Task RenewMessageLockAsync(
            ServiceBusReceivedMessage message,
            CancellationToken cancellationToken = default
        ) => _recorder.Renew();

        public override ValueTask DisposeAsync()
        {
            _recorder.Close();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeSessionReceiver : ServiceBusSessionReceiver
    {
        private readonly Recorder _recorder = new();

        public FakeTimeProvider? Time { get; set; }

        public string Entries => _recorder.Entries;

        public int Renewals => _recorder.Renewals;

        public bool Disposed => _recorder.Entries.Contains("closed", StringComparison.Ordinal);

        public override DateTimeOffset SessionLockedUntil => (Time?.GetUtcNow() ?? Now).AddSeconds(30);

        public void Deliver(params ServiceBusReceivedMessage?[] messages) => _recorder.Deliver(messages);

        public override Task<ServiceBusReceivedMessage> ReceiveMessageAsync(
            TimeSpan? maxWaitTime = null,
            CancellationToken cancellationToken = default
        ) => _recorder.ReceiveAsync(cancellationToken)!;

        public override Task CompleteMessageAsync(
            ServiceBusReceivedMessage message,
            CancellationToken cancellationToken = default
        ) => _recorder.Settle("complete", message);

        public override Task RenewSessionLockAsync(CancellationToken cancellationToken = default) => _recorder.Renew();

        public override ValueTask DisposeAsync()
        {
            _recorder.Close();
            return ValueTask.CompletedTask;
        }
    }
#pragma warning restore CA2215
}
