namespace NetEvolve.Pulse.Tests.Integration.AzureServiceBus;

using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Azure.Messaging.ServiceBus;
using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Assertions.Extensions;
using TUnit.Core;

/// <summary>
/// Queues on the Azure Service Bus emulator. Every "application" is its own host with its own client.
/// </summary>
[ClassDataSource<ServiceBusContainerFixture>(Shared = SharedType.PerTestSession)]
[TestGroup("AzureServiceBus")]
[Timeout(300_000)]
[NotInParallel]
public sealed class AzureServiceBusQueueIntegrationTests(ServiceBusContainerFixture containerFixture) : IAsyncDisposable
{
    // The shortest lock the tests can rely on, so that a missing renewal shows up quickly.
    private static readonly TimeSpan LockDuration = TimeSpan.FromSeconds(5);

    private readonly string _queue = $"pulse.queue.{Guid.NewGuid():N}";
    private bool _created;

    public async ValueTask DisposeAsync()
    {
        if (_created)
        {
            _ = await containerFixture.Administration.DeleteQueueAsync(_queue);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Items_of_a_producer_are_consumed_by_another_application_in_order(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(strictOrder, cancellationToken);
        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, strictOrder, cancellationToken);
        await using var producer = await StartProducerAsync(strictOrder, cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 1, 2, 3, 4, 5);

        _ = await Assert.That(await sink.TakeAsync(5, cancellationToken)).IsEqualTo("1,2,3,4,5");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Shutdown_returns_unprocessed_items_to_the_broker(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(strictOrder, cancellationToken);
        await using var producer = await StartProducerAsync(strictOrder, cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1, 2, 3);
        var started = new Sink { Handle = static token => Task.Delay(Timeout.Infinite, token) };
        await using (
            var first = await StartConsumerAsync(started, strictOrder, cancellationToken, o =>
                o.ShutdownDrainTimeout = default
            )
        )
        {
            _ = await started.TakeAsync(1, cancellationToken);
            await first.StopAsync(cancellationToken);
        }

        var sink = new Sink();
        await using var second = await StartConsumerAsync(sink, strictOrder, cancellationToken);

        _ = await Assert.That(await sink.TakeAsync(3, cancellationToken)).IsEqualTo("1,2,3");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Failed_item_is_moved_to_the_dead_letter_queue(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(strictOrder, cancellationToken);
        var sink = new Sink { Handle = static _ => throw new InvalidOperationException("boom") };
        await using var consumer = await StartConsumerAsync(sink, strictOrder, cancellationToken, o =>
            o.MaxRetryCount = 0
        );

        await EnqueueAsync(consumer, cancellationToken, 7);

        await using var client = new ServiceBusClient(containerFixture.ConnectionString);
        await using var deadLetters = client.CreateReceiver(
            _queue,
            new ServiceBusReceiverOptions { SubQueue = SubQueue.DeadLetter }
        );
        var dead = await deadLetters.ReceiveMessageAsync(TimeSpan.FromSeconds(30), cancellationToken);
        _ = await Assert.That(Encoding.UTF8.GetString(dead!.Body)).IsEqualTo("""{"Id":7}""");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Delayed_items_are_delivered_when_they_are_due(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(strictOrder, cancellationToken);
        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, strictOrder, cancellationToken);
        await using var producer = await StartProducerAsync(strictOrder, cancellationToken, b => b.UseDelay = true);
        var elapsed = Stopwatch.StartNew();

        await producer.Queue.EnqueueAsync(
            new QueueJob(1),
            new QueueEnqueueOptions { Delay = TimeSpan.FromSeconds(12) },
            cancellationToken
        );
        await producer.Queue.EnqueueAsync(
            new QueueJob(2),
            new QueueEnqueueOptions { Delay = TimeSpan.FromSeconds(6) },
            cancellationToken
        );
        await EnqueueAsync(producer, cancellationToken, 3);

        _ = await Assert.That(await sink.TakeAsync(3, cancellationToken)).IsEqualTo("3,2,1");
        // Well below the twelve seconds, so that a difference between the clocks cannot fail the test.
        _ = await Assert.That(elapsed.Elapsed).IsGreaterThan(TimeSpan.FromSeconds(8));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Consumer_that_outlasts_the_lock_duration_gets_the_item_once(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(strictOrder, cancellationToken);
        var sink = new Sink { Handle = static token => Task.Delay(LockDuration * 2.5, token) };
        await using var consumer = await StartConsumerAsync(sink, strictOrder, cancellationToken);

        await EnqueueAsync(consumer, cancellationToken, 1, 2);

        _ = await Assert.That(await sink.TakeAsync(2, cancellationToken)).IsEqualTo("1,2");
        await Task.Delay(LockDuration * 3, cancellationToken);
        _ = await Assert.That(sink.Count).IsEqualTo(0);
        var properties = await containerFixture.Administration.GetQueueRuntimePropertiesAsync(
            _queue,
            cancellationToken
        );
        _ = await Assert.That(properties.Value.TotalMessageCount).IsEqualTo(0);
    }

    [Test]
    public async Task Strict_order_has_a_single_active_consumer_and_a_standby(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(true, cancellationToken);
        var first = new Sink();
        var second = new Sink();
        await using var one = await StartConsumerAsync(first, true, cancellationToken);
        await using var producer = await StartProducerAsync(true, cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1);
        _ = await first.TakeAsync(1, cancellationToken);
        await using var two = await StartConsumerAsync(second, true, cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 2, 3);

        _ = await Assert.That(await first.TakeAsync(2, cancellationToken)).IsEqualTo("2,3");
        _ = await Assert.That(second.Count).IsEqualTo(0);

        await one.StopAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 4);

        _ = await Assert.That(await second.TakeAsync(1, cancellationToken)).IsEqualTo("4");
    }

    [Test]
    public async Task Competing_consumers_share_the_items(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(false, cancellationToken);
        using var gate = new SemaphoreSlim(0);
        var first = new Sink { Handle = token => gate.WaitAsync(token) };
        var second = new Sink();
        await using var one = await StartConsumerAsync(first, false, cancellationToken);
        await using var producer = await StartProducerAsync(false, cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1);
        _ = await first.TakeAsync(1, cancellationToken);
        await using var two = await StartConsumerAsync(second, false, cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 2);

        _ = await Assert.That(await second.TakeAsync(1, cancellationToken)).IsEqualTo("2");
        _ = gate.Release();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Queue_that_disagrees_on_sessions_fails_at_startup(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueueAsync(!strictOrder, cancellationToken);

        _ = await Assert
            .That(async () => (await StartProducerAsync(strictOrder, cancellationToken)).Queue)
            .Throws<NotSupportedException>();
        _ = await Assert
            .That(async () => (await StartConsumerAsync(new Sink(), strictOrder, cancellationToken)).Queue)
            .Throws<NotSupportedException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Missing_queue_fails_at_startup_and_is_not_created(
        bool strictOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(async () => (await StartProducerAsync(strictOrder, cancellationToken)).Queue)
            .Throws<InvalidOperationException>();

        var exists = await containerFixture.Administration.QueueExistsAsync(_queue, cancellationToken);
        _ = await Assert.That(exists.Value).IsFalse();
    }

    private async Task CreateQueueAsync(bool sessions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await containerFixture.Administration.CreateQueueAsync(
            new CreateQueueOptions(_queue) { RequiresSession = sessions, LockDuration = LockDuration },
            cancellationToken
        );
        _created = true;
    }

    private Task<Application> StartConsumerAsync(
        Sink sink,
        bool strictOrder,
        CancellationToken cancellationToken,
        Action<QueueOptions<QueueJob>>? configure = null
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return StartAsync(
            x =>
                x.AddQueue<QueueJob, JobConsumer>(o =>
                {
                    _ = o.UseAzureServiceBus(b =>
                    {
                        b.QueueName = _queue;
                        b.StrictOrder = strictOrder;
                    });
                    configure?.Invoke(o);
                }),
            sink,
            cancellationToken
        );
    }

    private Task<Application> StartProducerAsync(
        bool strictOrder,
        CancellationToken cancellationToken,
        Action<QueueBrokerOptions>? broker = null
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return StartAsync(
            x =>
                x.AddQueue<QueueJob>(o =>
                    o.UseAzureServiceBus(b =>
                    {
                        b.QueueName = _queue;
                        b.StrictOrder = strictOrder;
                        broker?.Invoke(b);
                    })
                ),
            new Sink(),
            cancellationToken
        );
    }

    private async Task<Application> StartAsync(
        Action<IMediatorBuilder> configure,
        Sink sink,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

#pragma warning disable CA2000 // The application disposes it.
        var client = new ServiceBusClient(containerFixture.ConnectionString);
#pragma warning restore CA2000
        var services = new ServiceCollection();
        _ = services.AddLogging().AddSingleton(client).AddSingleton(sink).AddPulse(configure);
        var application = new Application(services.BuildServiceProvider(validateScopes: true), client);

        try
        {
            foreach (var service in application.Services.GetServices<IHostedService>())
            {
                await service.StartAsync(cancellationToken);
            }
        }
        catch
        {
            await application.DisposeAsync();
            throw;
        }

        return application;
    }

    private static async Task EnqueueAsync(
        Application application,
        CancellationToken cancellationToken,
        params int[] ids
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var id in ids)
        {
            await application.Queue.EnqueueAsync(new QueueJob(id), cancellationToken: cancellationToken);
        }
    }

    private sealed class Application(ServiceProvider services, ServiceBusClient client) : IAsyncDisposable
    {
        public IServiceProvider Services => services;

        public IQueueHandler<QueueJob> Queue => services.GetRequiredService<IQueueHandler<QueueJob>>();

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var service in services.GetServices<IHostedService>())
            {
                await service.StopAsync(cancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await services.DisposeAsync();
            await client.DisposeAsync();
        }
    }

    internal sealed record QueueJob(int Id);

    internal sealed class Sink
    {
        private readonly Channel<string> _entries = Channel.CreateUnbounded<string>();

        public Func<CancellationToken, Task> Handle { get; init; } = static _ => Task.CompletedTask;

        public int Count => _entries.Reader.Count;

        public Task AddAsync(string entry, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _ = _entries.Writer.TryWrite(entry);
            return Handle(cancellationToken);
        }

        public async Task<string> TakeAsync(int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var taken = new List<string>(count);
            while (taken.Count < count)
            {
                taken.Add(await _entries.Reader.ReadAsync(cancellationToken));
            }

            return string.Join(',', taken);
        }
    }

    internal sealed class JobConsumer(Sink sink) : IQueueConsumer<QueueJob>
    {
        public Task ConsumeAsync(QueueJob item, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return sink.AddAsync($"{item.Id}", cancellationToken);
        }
    }
}
