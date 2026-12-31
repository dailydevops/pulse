namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("Queues")]
[Timeout(60_000)]
public sealed class BrokerQueueTests
{
    private const string One = """{"Id":1}""";
    private const string Two = """{"Id":2}""";

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static TestHost Consume(FakeBroker broker, Action<QueueOptions<Job>>? configure = null) =>
        TestHost.Create(x =>
            x.AddQueue<Job, Consumer>(o =>
            {
                _ = o.UseBroker(new FakeBrokerOptions(broker));
                configure?.Invoke(o);
            })
        );

    private static TestHost Produce(FakeBrokerOptions options) =>
        TestHost.Create(x => x.AddQueue<Job>(o => o.UseBroker(options)));

    [Test]
    public async Task Producer_enqueue_sends_the_serialized_item(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Produce(new FakeBrokerOptions(broker));
        await host.StartAsync(cancellationToken);

        await host.Queue.EnqueueAsync(new Job(1), cancellationToken: cancellationToken);
        await host.StopAsync(cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo("init send");
        _ = await Assert.That(broker.Sent.Single()).IsEqualTo((One, null));
        _ = await Assert.That(broker.QueueName).IsEqualTo(typeof(Job).FullName!);
    }

    [Test]
    public async Task Queue_name_can_be_overridden_and_generic_names_have_no_assembly_version(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var named = new FakeBroker();
        await using var host = Produce(new FakeBrokerOptions(named) { QueueName = "jobs" });
        _ = host.Queue;

        using var generic = new FakeBroker();
        await using var other = TestHost.Create(x =>
            x.AddQueue<List<Job>>(o => o.UseBroker(new FakeBrokerOptions(generic)))
        );
        _ = other.Services.GetRequiredService<IQueueHandler<List<Job>>>();

        _ = await Assert.That(named.QueueName).IsEqualTo("jobs");
        _ = await Assert.That(generic.QueueName).IsEqualTo(typeof(List<Job>).ToString());
        _ = await Assert.That(generic.QueueName).DoesNotContain("Version");
    }

    [Test]
    public async Task Enqueue_before_start_initializes_the_broker_once(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Produce(new FakeBrokerOptions(broker));

        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo("init send send");
    }

    [Test]
    public async Task Failed_initialization_fails_the_start_and_is_tried_again(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker { InitializeFailure = new NotSupportedException("no delay") };
        await using var host = Produce(new FakeBrokerOptions(broker));

        _ = await Assert.That(() => host.StartAsync(cancellationToken)).Throws<NotSupportedException>();
        broker.InitializeFailure = null;
        await host.EnqueueAsync([1], cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo("init init send");
    }

    [Test]
    public async Task Delayed_item_is_sent_with_its_due_time(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Produce(new FakeBrokerOptions(broker) { UseDelay = true });
        var now = host.Time.GetUtcNow();

        await host.EnqueueDelayedAsync(1, Second, cancellationToken);
        await host.Queue.EnqueueAsync(new Job(1), new QueueEnqueueOptions { DueAt = now }, cancellationToken);

        _ = await Assert
            .That(broker.Sent.Select(x => x.DueAt))
            .IsEquivalentTo(new DateTimeOffset?[] { now + Second, null });
    }

    [Test]
    public async Task Delay_without_declaration_is_rejected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Produce(new FakeBrokerOptions(broker));

        _ = await Assert
            .That(() => host.EnqueueDelayedAsync(1, Second, cancellationToken))
            .Throws<NotSupportedException>();
        _ = await Assert.That(broker.Sent).IsEmpty();
    }

    [Test]
    public async Task Invalid_enqueue_is_rejected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Produce(new FakeBrokerOptions(broker) { UseDelay = true });

        _ = await Assert
            .That(() => host.Queue.EnqueueAsync(null!, cancellationToken: cancellationToken))
            .Throws<ArgumentNullException>();
        _ = await Assert
            .That(() => host.EnqueueDelayedAsync(1, -Second, cancellationToken))
            .Throws<ArgumentOutOfRangeException>();
        _ = await Assert.That(broker.Sent).IsEmpty();
    }

    [Test]
    public async Task Unsupported_options_fail_at_registration(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        Action<QueueOptions<Job>>[] unsupported =
        [
            o => o.UseLifo(),
            o => o.UseProcessor<OldestFirstProcessor>(),
            o => o.Capacity = 1,
            o => o.DeduplicationKey = x => $"{x.Id}",
            o => o.UseBroker(new FakeBrokerOptions(broker) { Strict = false, StrictOrder = true }),
            o => o.UseBroker(new FakeBrokerOptions(broker) { Delay = false, UseDelay = true }),
        ];

        foreach (var option in unsupported)
        {
            _ = await Assert.That(() => RegisterAsync(option)).Throws<NotSupportedException>();
        }
    }

    private static async Task RegisterAsync(Action<QueueOptions<Job>> option)
    {
        using var broker = new FakeBroker();
        await using var host = Consume(broker, option);
    }

    [Test]
    public async Task Supported_options_are_accepted(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();

        await using var host = Consume(broker, o =>
            o.UseLifo().UseFifo().UseBroker(new FakeBrokerOptions(broker) { StrictOrder = true, UseDelay = true })
        );

        _ = await Assert.That(host.Queue).IsNotNull();
    }

    [Test]
    public async Task Producer_without_a_broker_is_rejected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() => TestHost.Create(x => x.AddQueue<Job>(_ => { })))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Consumed_item_is_completed(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Consume(broker);
        broker.Deliver(One, Two);

        await host.StartAsync(cancellationToken);
        await broker.WaitForAsync(4, cancellationToken);
        await host.StopAsync(cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo($"init receiver complete:{One} complete:{Two} closed");
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Item_that_fails_all_retries_is_reported_and_dead_lettered(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        var failed = new List<int>();
        await using var host = Consume(broker, o =>
        {
            o.MaxRetryCount = 1;
            o.RetryBaseDelay = TimeSpan.Zero;
            o.OnFailed = (_, item, _, _) =>
            {
                failed.Add(item.Id);
                return Task.CompletedTask;
            };
        });
        host.Recorder.OnConsume = static (_, _) => throw new InvalidOperationException("boom");
        broker.Deliver(One);

        await host.StartAsync(cancellationToken);
        await broker.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo($"init receiver dead-letter:{One}");
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1");
        _ = await Assert.That(failed).IsEquivalentTo([1]);
    }

    [Test]
    [Arguments("not json")]
    [Arguments("null")]
    public async Task Unreadable_message_is_dead_lettered(string body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Consume(broker);
        broker.Deliver(body, Two);

        await host.StartAsync(cancellationToken);
        await broker.WaitForAsync(4, cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo($"init receiver dead-letter:{body} complete:{Two}");
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2");
    }

    [Test]
    public async Task Shutdown_lets_the_running_item_finish(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Consume(broker);
        using var release = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, _) => release.WaitAsync(CancellationToken.None);
        broker.Deliver(One, Two);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        _ = release.Release();
        await stop;

        _ = await Assert.That(broker.Entries).IsEqualTo($"init receiver complete:{One} closed");
    }

    [Test]
    public async Task Shutdown_returns_the_item_that_exceeds_the_drain_timeout(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Consume(broker, o => o.ShutdownDrainTimeout = TimeSpan.Zero);
        host.Recorder.OnConsume = static (_, token) => Task.Delay(Timeout.Infinite, token);
        broker.Deliver(One);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo($"init receiver abandon:{One} closed");
    }

    [Test]
    public async Task Exhausted_host_timeout_closes_the_receiver_of_a_hung_consumer(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Consume(broker);
        using var release = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, _) => release.WaitAsync(CancellationToken.None);
        broker.Deliver(One);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        foreach (var service in host.Services.GetServices<IHostedService>())
        {
            await service.StopAsync(new CancellationToken(canceled: true));
        }

        _ = await Assert.That(broker.Entries).IsEqualTo("init receiver closed");
        _ = release.Release();
    }

    [Test]
    public async Task Lost_receiver_is_replaced_after_a_pause(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker { FailNextReceive = true };
        await using var host = Consume(broker);
        broker.Deliver(One);

        await host.StartAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(Second, cancellationToken);
        host.Time.Advance(Second);
        await broker.WaitForAsync(5, cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo($"init receiver closed receiver complete:{One}");
        _ = await Assert.That(host.Log.Messages).Contains(x => x.Contains("receiver", StringComparison.Ordinal));
    }

    [Test]
    public async Task Shutdown_during_the_pause_after_a_failure_ends_the_worker(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker { FailNextReceive = true };
        await using var host = Consume(broker);
        await host.StartAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(Second, cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo("init receiver closed");
    }

    [Test]
    public async Task Receiver_that_fails_to_close_does_not_fail_the_shutdown(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker { FailClose = true };
        await using var host = Consume(broker);
        await host.StartAsync(cancellationToken);
        await broker.WaitForAsync(2, cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(broker.Entries).IsEqualTo("init receiver closed");
        _ = await Assert.That(host.Log.Messages).Contains(x => x.Contains("receiver", StringComparison.Ordinal));
    }

    [Test]
    public async Task Shutdown_while_the_receiver_is_created_is_no_failure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker { BlockReceiverCreation = true };
        await using var host = Consume(broker);
        await host.StartAsync(cancellationToken);
        await broker.WaitForAsync(2, cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Log.Messages).DoesNotContain(x => x.Contains("receiver", StringComparison.Ordinal));
    }

    [Test]
    public async Task Disposing_the_provider_disposes_the_broker(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        await using var host = Consume(broker);
        await host.StartAsync(cancellationToken);
        await broker.WaitForAsync(2, cancellationToken);

        await host.DisposeAsync();

        _ = await Assert.That(broker.Disposed).IsTrue();
    }

    [Test]
    public async Task Synchronously_disposed_provider_disposes_the_broker(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var broker = new FakeBroker();
        var services = new ServiceCollection();
        _ = services.AddLogging().AddPulse(x => x.AddQueue<Job>(o => o.UseBroker(new FakeBrokerOptions(broker))));
        var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<IQueueHandler<Job>>();

#pragma warning disable CA1849, VSTHRD103 // The synchronous path is what is tested.
        provider.Dispose();
#pragma warning restore CA1849, VSTHRD103

        _ = await Assert.That(broker.Disposed).IsTrue();
    }
}
