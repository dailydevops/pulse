namespace NetEvolve.Pulse.Tests.Unit.AzureQueueStorage;

using System.Collections.Concurrent;
using System.Text;
using Azure;
using Azure.Storage.Queues;
using Azure.Storage.Queues.Models;
using Microsoft.Extensions.DependencyInjection;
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

    private FakeQueue Poison => _service.Queue("jobs-poison");

    private sealed record Job(int Id);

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
    [Arguments("abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcde")]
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
    [Arguments("abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcd")]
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
    public async Task InitializeAsync_Checks_both_queues(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();

        await broker.InitializeAsync(cancellationToken);

        _ = await Assert.That(Queue.Peeks).IsEqualTo(1);
        _ = await Assert.That(Poison.Peeks).IsEqualTo(1);
    }

    [Test]
    [Arguments("jobs")]
    [Arguments("jobs-poison")]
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

        _ = await Assert.That(Poison.Peeks).IsEqualTo(1);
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
        _ = await Assert.That(Poison.Sent.Single().Text).IsEqualTo("not base64!");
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
    public async Task DeadLetterAsync_Moves_the_message_to_the_poison_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var broker = Create();
        await using var receiver = await broker.CreateReceiverAsync(cancellationToken);
        Queue.Deliver("1");

        await receiver.DeadLetterAsync(await receiver.ReceiveAsync(cancellationToken), cancellationToken);

        _ = await Assert.That(Poison.Sent.Single()).IsEqualTo(("MQ==", (TimeSpan?)null, (TimeSpan?)NeverExpires));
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

    private static void Register(Action<QueueBrokerOptions> configure) =>
        new ServiceCollection().AddPulse(x => x.AddQueue<Job>(o => o.UseAzureQueueStorage(configure)));

    private AzureQueueStorageQueueBroker Create() => new(_service, "jobs", _time);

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

        public int Peeks { get; private set; }

        public int Receives { get; private set; }

        public int Updates { get; private set; }

        public TimeSpan? VisibilityOfReceive { get; private set; }

        public string Entries => string.Join(',', _entries);

        public void Deliver(string body) => DeliverRaw(Convert.ToBase64String(Encoding.UTF8.GetBytes(body)));

        public void DeliverRaw(string text)
        {
            var id = $"{Interlocked.Increment(ref _delivered)}";
            _messages.Enqueue(QueuesModelFactory.QueueMessage(id, "pop0", new BinaryData(text), 1));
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

        private static Task<Response<T>> Respond<T>(T value) => Task.FromResult(Response.FromValue(value, null!));
    }
}
