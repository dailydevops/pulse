namespace NetEvolve.Pulse.Tests.Unit.AzureQueueStorage;

using System.Collections.Concurrent;
using System.Text;
using Azure;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("AzureQueueStorage")]
[Timeout(60_000)]
public sealed class AzureQueueStorageQueueTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan NeverExpires = TimeSpan.FromSeconds(-1);

    private readonly FakeTimeProvider _time = new(Now);
    private readonly FakeService _service = new();

    private FakeQueue Queue => _service.Queue("jobs");

    private FakeQueue DeadLetter => _service.Queue("jobs-dead-letter");

    private sealed record Job(int Id);

    private sealed class JobConsumer(ConcurrentQueue<int> consumed) : IQueueConsumer<Job>
    {
        public Task ConsumeAsync(Job item, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            consumed.Enqueue(item.Id);
            return Task.CompletedTask;
        }
    }

    [Test]
    public async Task UseAzureQueueStorage_Registers_the_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services
            .AddLogging()
            .AddSingleton<QueueServiceClient>(_service)
            .AddPulse(x => x.AddQueue<Job>(o => o.UseAzureQueueStorage(b => b.QueueName = "jobs")));
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        await provider.GetRequiredService<IQueueHandler<Job>>().EnqueueAsync(new Job(1), null, cancellationToken);

        _ = await Assert.That(Decode(Queue.Sent.Single().Text)).IsEqualTo("""{"Id":1}""");
    }

    [Test]
    public async Task UseAzureQueueStorage_Without_queue_name_throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert.That(() => Register(_ => { })).Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("ab")]
    [Arguments("Jobs")]
    [Arguments("my.jobs")]
    [Arguments("my_jobs")]
    [Arguments("-jobs")]
    [Arguments("jobs-")]
    [Arguments("my--jobs")]
    [Arguments("jobs\n")]
    [Arguments("abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz")]
    public async Task UseAzureQueueStorage_Invalid_queue_name_throws(
        string queueName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert.That(() => Register(b => b.QueueName = queueName)).Throws<InvalidOperationException>();
    }

    [Test]
    [Arguments("abc")]
    [Arguments("my-jobs-2")]
    [Arguments("abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxy")]
    public async Task UseAzureQueueStorage_Valid_queue_name_succeeds(
        string queueName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert.That(() => Register(b => b.QueueName = queueName)).ThrowsNothing();
    }

    [Test]
    public async Task UseAzureQueueStorage_Delay_is_supported(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() =>
                Register(b =>
                {
                    b.QueueName = "jobs";
                    b.UseDelay = true;
                })
            )
            .ThrowsNothing();
    }

    [Test]
    public async Task UseAzureQueueStorage_Strict_order_throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() =>
                Register(b =>
                {
                    b.QueueName = "jobs";
                    b.StrictOrder = true;
                })
            )
            .Throws<NotSupportedException>();
    }

    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task UseAzureQueueStorage_Delivery_limit_below_one_throws(
        int maxDeliveryCount,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() =>
                Register(b =>
                {
                    b.QueueName = "jobs";
                    b.MaxDeliveryCount = maxDeliveryCount;
                })
            )
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task Delivery_limit_is_ten_by_default(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var limit = 0;
        Register(b =>
        {
            b.QueueName = "jobs";
            limit = b.MaxDeliveryCount;
        });

        _ = await Assert.That(limit).IsEqualTo(10);
    }

    [Test]
    public async Task ReceiveAsync_Message_within_the_delivery_limit_is_delivered(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create(maxDeliveryCount: 3);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1", dequeueCount: 3);

        var message = await receiver.ReceiveAsync(cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString(message.Body.Span)).IsEqualTo("1");
        _ = await Assert.That(DeadLetter.Sent).IsEmpty();
    }

    [Test]
    public async Task ReceiveAsync_Message_beyond_the_delivery_limit_is_dead_lettered(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create(maxDeliveryCount: 3);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1", dequeueCount: 4);
        Queue.Deliver("2");

        var message = await receiver.ReceiveAsync(cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString(message.Body.Span)).IsEqualTo("2");
        _ = await Assert.That(DeadLetter.Sent.Single()).IsEqualTo(("MQ==", (TimeSpan?)null, (TimeSpan?)NeverExpires));
        _ = await Assert.That(Queue.Entries).IsEqualTo("delete:1:pop0");
    }

    [Test]
    public async Task ReceiveAsync_Keeps_the_message_if_dead_lettering_fails(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        DeadLetter.SendFailure = new RequestFailedException(404, "missing");
        await using var broker = Create(maxDeliveryCount: 1);
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1", dequeueCount: 2);

        _ = await Assert
            .That(async () => await receiver.ReceiveAsync(cancellationToken))
            .Throws<RequestFailedException>();
        _ = await Assert.That(Queue.Entries).IsEqualTo("");
    }

    [Test]
    public async Task Message_beyond_the_configured_limit_reaches_neither_consumer_nor_OnFailed(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var consumed = new ConcurrentQueue<int>();
        var failed = 0;
        var services = new ServiceCollection();
        _ = services
            .AddLogging()
            .AddSingleton<QueueServiceClient>(_service)
            .AddSingleton(consumed)
            .AddPulse(x =>
                x.AddQueue<Job, JobConsumer>(o =>
                {
                    _ = o.UseAzureQueueStorage(b =>
                    {
                        b.QueueName = "jobs";
                        b.MaxDeliveryCount = 2;
                    });
                    o.OnFailed = (_, _, _, _) =>
                    {
                        _ = Interlocked.Increment(ref failed);
                        return Task.CompletedTask;
                    };
                })
            );
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        Queue.Deliver("""{"Id":1}""", dequeueCount: 3);
        Queue.Deliver("""{"Id":2}""", dequeueCount: 2);

        foreach (var service in provider.GetServices<IHostedService>())
        {
            await service.StartAsync(cancellationToken);
        }

        await AdvanceUntilAsync(() => !consumed.IsEmpty, cancellationToken);

        _ = await Assert.That(string.Join(',', consumed)).IsEqualTo("2");
        _ = await Assert.That(failed).IsEqualTo(0);
        _ = await Assert.That(DeadLetter.Sent.Count).IsEqualTo(1);
    }

    [Test]
    public async Task InitializeAsync_Checks_both_queues(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();

        await broker.InitializeAsync(cancellationToken);

        _ = await Assert.That(Queue.Peeks).IsEqualTo(1);
        _ = await Assert.That(DeadLetter.Peeks).IsEqualTo(1);
    }

    [Test]
    [Arguments("jobs")]
    [Arguments("jobs-dead-letter")]
    public async Task InitializeAsync_Missing_queue_throws(string missing, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _service.Queue(missing).PeekFailure = new RequestFailedException(404, "missing");
        await using var broker = Create();

        var exception = await Assert
            .That(() => broker.InitializeAsync(cancellationToken))
            .Throws<InvalidOperationException>();

        _ = await Assert.That(exception!.Message).Contains($"'{missing}'");
    }

    [Test]
    public async Task InitializeAsync_Without_permission_to_read_succeeds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Queue.PeekFailure = new RequestFailedException(403, "forbidden");
        await using var broker = Create();

        await broker.InitializeAsync(cancellationToken);

        _ = await Assert.That(DeadLetter.Peeks).IsEqualTo(1);
    }

    [Test]
    public async Task InitializeAsync_Other_failure_propagates(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Queue.PeekFailure = new RequestFailedException(500, "broken");
        await using var broker = Create();

        _ = await Assert.That(() => broker.InitializeAsync(cancellationToken)).Throws<RequestFailedException>();
    }

    [Test]
    public async Task SendAsync_Item_never_expires(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();

        await broker.SendAsync("x"u8.ToArray(), null, cancellationToken);

        _ = await Assert.That(Queue.Sent.Single()).IsEqualTo(("eA==", (TimeSpan?)null, (TimeSpan?)NeverExpires));
    }

    [Test]
    [Arguments(1.5, 2.0)]
    [Arguments(604_800.0, 604_800.0)]
    [Arguments(-1.0, null)]
    public async Task SendAsync_Delay_is_the_visibility_timeout_in_whole_seconds(
        double delay,
        double? expected,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();

        await broker.SendAsync("x"u8.ToArray(), Now.AddSeconds(delay), cancellationToken);

        _ = await Assert.That(Queue.Sent.Single().Visibility?.TotalSeconds).IsEqualTo(expected);
    }

    [Test]
    public async Task SendAsync_Delay_above_seven_days_throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();

        _ = await Assert
            .That(() => broker.SendAsync("x"u8.ToArray(), Now.AddDays(7).AddSeconds(1), cancellationToken))
            .Throws<NotSupportedException>();
        _ = await Assert.That(Queue.Sent).IsEmpty();
    }

    [Test]
    public async Task ReceiveAsync_Polls_until_a_message_arrives(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        var receive = receiver.ReceiveAsync(cancellationToken).AsTask();

        await AdvanceUntilAsync(() => Queue.Receives >= 6, cancellationToken);
        Queue.Deliver("1");
        await AdvanceUntilAsync(() => receive.IsCompleted, cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString((await receive).Body.Span)).IsEqualTo("1");
        _ = await Assert.That(Queue.VisibilityOfReceive).IsEqualTo(TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task ReceiveAsync_Canceled_keeps_the_message_for_the_next_call(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var first = receiver.ReceiveAsync(canceled.Token).AsTask();
        await canceled.CancelAsync();
        _ = await Assert.That(() => first.WaitAsync(cancellationToken)).Throws<OperationCanceledException>();

        Queue.Deliver("1");
        var second = receiver.ReceiveAsync(cancellationToken).AsTask();
        await AdvanceUntilAsync(() => second.IsCompleted, cancellationToken);

        _ = await Assert.That(Encoding.UTF8.GetString((await second).Body.Span)).IsEqualTo("1");
    }

    [Test]
    public async Task ReceiveAsync_Failure_is_reported_once(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Queue.ReceiveFailure = new RequestFailedException(500, "broken");
        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);

        _ = await Assert
            .That(async () => await receiver.ReceiveAsync(cancellationToken))
            .Throws<RequestFailedException>();
        Queue.Deliver("1");

        var message = await receiver.ReceiveAsync(cancellationToken);
        _ = await Assert.That(message.Body.Length).IsEqualTo(1);
    }

    [Test]
    public async Task ReceiveAsync_Message_that_is_not_base64_has_no_body_and_keeps_its_text(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.DeliverRaw("not base64!");

        var message = await receiver.ReceiveAsync(cancellationToken);
        await receiver.DeadLetterAsync(message, cancellationToken);

        _ = await Assert.That(message.Body.Length).IsEqualTo(0);
        _ = await Assert.That(DeadLetter.Sent.Single().Text).IsEqualTo("not base64!");
    }

    [Test]
    public async Task CompleteAsync_Deletes_the_message(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");

        await receiver.CompleteAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);

        _ = await Assert.That(Queue.Entries).IsEqualTo("delete:1:pop0");
    }

    [Test]
    public async Task AbandonAsync_Makes_the_message_visible(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");

        await receiver.AbandonAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);

        _ = await Assert.That(Queue.Entries).IsEqualTo("update:1:pop0:0");
    }

    [Test]
    public async Task DeadLetterAsync_Moves_the_message_to_the_dead_letter_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");

        await receiver.DeadLetterAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);

        _ = await Assert.That(DeadLetter.Sent.Single()).IsEqualTo(("MQ==", (TimeSpan?)null, (TimeSpan?)NeverExpires));
        _ = await Assert.That(Queue.Entries).IsEqualTo("delete:1:pop0");
    }

    [Test]
    public async Task Receiver_renews_the_visibility_and_settles_with_the_latest_receipt(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");
        var message = await receiver.ReceiveAsync(cancellationToken);

        await AdvanceUntilAsync(() => Queue.Updates >= 2, cancellationToken);
        await receiver.CompleteAsync(message, cancellationToken);
        var updates = Queue.Updates;
        _time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50, cancellationToken);

        _ = await Assert.That(Queue.Entries).StartsWith("update:1:pop0:30,update:1:pop1:30,");
        _ = await Assert.That(Queue.Entries).EndsWith($"delete:1:pop{updates}");
        _ = await Assert.That(Queue.Updates).IsEqualTo(updates);
    }

    [Test]
    public async Task Receiver_retries_a_failed_renewal(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.UpdateFailures.Enqueue(new RequestFailedException(503, "busy"));
        Queue.Deliver("1");
        _ = await receiver.ReceiveAsync(cancellationToken);

        await AdvanceUntilAsync(() => Queue.Updates >= 2, cancellationToken);

        _ = await Assert.That(Queue.UpdateFailures.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Receiver_retries_a_failed_renewal_before_the_message_gets_visible(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.UpdateFailures.Enqueue(new RequestFailedException(503, "busy"));
        Queue.Deliver("1");
        _ = await receiver.ReceiveAsync(cancellationToken);

        await ElapseAsync(15, cancellationToken);
        _ = await Assert.That(Queue.Updates).IsEqualTo(1);
        await ElapseAsync(2, cancellationToken);
        _ = await Assert.That(Queue.Updates).IsEqualTo(2);

        // After a success the next renewal is due in fifteen seconds again.
        await ElapseAsync(2, cancellationToken);
        _ = await Assert.That(Queue.Updates).IsEqualTo(2);
        await ElapseAsync(13, cancellationToken);
        _ = await Assert.That(Queue.Updates).IsEqualTo(3);
    }

    [Test]
    public async Task DisposeAsync_Does_not_wait_for_a_hung_renewal(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");
        _ = await receiver.ReceiveAsync(cancellationToken);
        Queue.HangNextUpdate = true;
        await ElapseAsync(15, cancellationToken);

        var disposed = receiver.DisposeAsync().AsTask();
        await ElapseAsync(10, cancellationToken);
        await disposed.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        _ = await Assert.That(Queue.Entries).IsEqualTo("update:1:pop0:0");
    }

    [Test]
    public async Task Receiver_stops_renewing_a_lost_message(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.UpdateFailures.Enqueue(new RequestFailedException(404, "lost"));
        Queue.Deliver("1");
        _ = await receiver.ReceiveAsync(cancellationToken);

        await AdvanceUntilAsync(() => Queue.Updates >= 1, cancellationToken);
        _time.Advance(TimeSpan.FromHours(1));
        await Task.Delay(50, cancellationToken);

        _ = await Assert.That(Queue.Updates).IsEqualTo(1);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task DisposeAsync_Returns_the_unsettled_message(bool fails, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");
        _ = await receiver.ReceiveAsync(cancellationToken);
        if (fails)
        {
            Queue.UpdateFailures.Enqueue(new RequestFailedException(404, "lost"));
        }

        await receiver.DisposeAsync();
        await receiver.DisposeAsync();

        _ = await Assert.That(Queue.Entries).IsEqualTo(fails ? "" : "update:1:pop0:0");
        _ = await Assert.That(Queue.Updates).IsEqualTo(1);
    }

    [Test]
    public async Task DisposeAsync_Ends_a_pending_receive(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        var receiver = await broker.CreateReceiverAsync(cancellationToken);
        var pending = receiver.ReceiveAsync(cancellationToken).AsTask();

        await receiver.DisposeAsync();

        _ = await Assert.That(() => pending.WaitAsync(cancellationToken)).Throws<OperationCanceledException>();
    }

    private static void Register(Action<AzureQueueStorageQueueOptions> configure) =>
        new ServiceCollection().AddPulse(x => x.AddQueue<Job>(o => o.UseAzureQueueStorage(configure)));

    private AzureQueueStorageQueueBroker Create(int maxDeliveryCount = 10) =>
        new(_service, "jobs", maxDeliveryCount, NullLogger<AzureQueueStorageQueueBroker>.Instance, _time);

    // Advances in one step and gives the continuations of the fired timers the time to run.
    private async Task ElapseAsync(int seconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _time.Advance(TimeSpan.FromSeconds(seconds));
        await Task.Delay(200, cancellationToken);
    }

    private static string Decode(string text) => Encoding.UTF8.GetString(Convert.FromBase64String(text));

    private async Task AdvanceUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (!condition())
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(5, cancellationToken);
        }
    }

    private sealed class FakeService : QueueServiceClient
    {
        private readonly Dictionary<string, FakeQueue> _queues = [];

        public FakeQueue Queue(string name)
        {
            if (!_queues.TryGetValue(name, out var queue))
            {
                _queues.Add(name, queue = new FakeQueue());
            }

            return queue;
        }

        public override QueueClient GetQueueClient(string queueName) => Queue(queueName);
    }

    private sealed class FakeQueue : QueueClient
    {
        private readonly ConcurrentQueue<QueueMessage> _messages = new();
        private readonly ConcurrentQueue<string> _entries = new();
        private int _delivered;

        public List<(string Text, TimeSpan? Visibility, TimeSpan? TimeToLive)> Sent { get; } = [];

        public Queue<Exception> UpdateFailures { get; } = new();

        public Exception? PeekFailure { get; set; }

        public Exception? ReceiveFailure { get; set; }

        public Exception? SendFailure { get; set; }

        public bool HangNextUpdate { get; set; }

        public int Peeks { get; private set; }

        public int Receives { get; private set; }

        public int Updates { get; private set; }

        public TimeSpan? VisibilityOfReceive { get; private set; }

        public string Entries => string.Join(',', _entries);

        public void Deliver(string body, long dequeueCount = 1) =>
            DeliverRaw(Convert.ToBase64String(Encoding.UTF8.GetBytes(body)), dequeueCount);

        public void DeliverRaw(string text, long dequeueCount = 1)
        {
            var id = $"{Interlocked.Increment(ref _delivered)}";
            _messages.Enqueue(QueuesModelFactory.QueueMessage(id, "pop0", new BinaryData(text), dequeueCount));
        }

        public override Task<Response<PeekedMessage[]>> PeekMessagesAsync(
            int? maxMessages = null,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            Peeks++;
            return PeekFailure is null
                ? Respond<PeekedMessage[]>([])
                : Task.FromException<Response<PeekedMessage[]>>(PeekFailure);
        }

        public override Task<Response<SendReceipt>> SendMessageAsync(
            string messageText,
            TimeSpan? visibilityTimeout = null,
            TimeSpan? timeToLive = null,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (SendFailure is { } failure)
            {
                return Task.FromException<Response<SendReceipt>>(failure);
            }

            Sent.Add((messageText, visibilityTimeout, timeToLive));
            return Respond<SendReceipt>(null!);
        }

        public override Task<Response<QueueMessage>> ReceiveMessageAsync(
            TimeSpan? visibilityTimeout = null,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            Receives++;
            VisibilityOfReceive = visibilityTimeout;
            if (ReceiveFailure is { } failure)
            {
                ReceiveFailure = null;
                return Task.FromException<Response<QueueMessage>>(failure);
            }

            return Respond(_messages.TryDequeue(out var message) ? message : null!);
        }

        public override Task<Response<UpdateReceipt>> UpdateMessageAsync(
            string messageId,
            string popReceipt,
            string? messageText = null,
            TimeSpan visibilityTimeout = default,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            Updates++;
            if (HangNextUpdate)
            {
                HangNextUpdate = false;
                return HangAsync<Response<UpdateReceipt>>(cancellationToken);
            }

            if (UpdateFailures.TryDequeue(out var failure))
            {
                return Task.FromException<Response<UpdateReceipt>>(failure);
            }

            _entries.Enqueue($"update:{messageId}:{popReceipt}:{visibilityTimeout.TotalSeconds}");
            var next = $"pop{int.Parse(popReceipt[3..], null) + 1}";
            return Respond(QueuesModelFactory.UpdateReceipt(next, default));
        }

        public override Task<Response> DeleteMessageAsync(
            string messageId,
            string popReceipt,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            _entries.Enqueue($"delete:{messageId}:{popReceipt}");

            return Task.FromResult<Response>(null!);
        }

        private static async Task<T> HangAsync<T>(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return default!;
        }

        private static Task<Response<T>> Respond<T>(T value) => Task.FromResult(Response.FromValue(value, null!));
    }
}
