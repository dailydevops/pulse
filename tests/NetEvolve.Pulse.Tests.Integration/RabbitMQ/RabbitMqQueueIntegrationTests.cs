namespace NetEvolve.Pulse.Tests.Integration.RabbitMQ;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using global::RabbitMQ.Client;
using global::RabbitMQ.Client.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Assertions.Extensions;
using TUnit.Core;

/// <summary>
/// Queues on a real RabbitMQ broker. Every "application" is its own host with its own connection.
/// </summary>
[ClassDataSource<RabbitMqContainerFixture>(Shared = SharedType.PerTestSession)]
[TestGroup("RabbitMQ")]
[Timeout(120_000)]
[NotInParallel]
public sealed class RabbitMqQueueIntegrationTests(RabbitMqContainerFixture containerFixture)
{
    private readonly string _queue = $"pulse.queue.{Guid.NewGuid():N}";

    [Test]
    public async Task Items_of_a_producer_are_consumed_by_another_application_in_order(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 1, 2, 3, 4, 5);

        _ = await Assert.That(await sink.TakeAsync(5, cancellationToken)).IsEqualTo("1,2,3,4,5");
    }

    [Test]
    public async Task Items_survive_the_restart_of_the_application_and_of_the_broker(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using (var producer = await StartProducerAsync(cancellationToken))
        {
            await EnqueueAsync(producer, cancellationToken, 1, 2, 3);
        }

        await containerFixture.RestartBrokerAsync(cancellationToken);

        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);

        _ = await Assert.That(await sink.TakeAsync(3, cancellationToken)).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Consumer_and_producer_recover_from_a_broker_restart(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1);
        _ = await sink.TakeAsync(1, cancellationToken);

        // The connection is open again before the client has recovered its channels; a channel that is opened in
        // between is replaced by the client, which fails a publish that is waiting for its confirm.
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        producer.Connection.RecoverySucceededAsync += (_, _) =>
        {
            _ = recovered.TrySetResult();
            return Task.CompletedTask;
        };
        await containerFixture.RestartBrokerAsync(cancellationToken);
        await recovered.Task.WaitAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 2);

        _ = await Assert.That(await sink.TakeAsync(1, cancellationToken)).IsEqualTo("2");
    }

    [Test]
    public async Task Shutdown_returns_unprocessed_items_to_the_broker(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var producer = await StartProducerAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1, 2, 3);
        var started = new Sink { Handle = static token => Task.Delay(Timeout.Infinite, token) };
        await using (
            var first = await StartConsumerAsync(started, cancellationToken, o => o.ShutdownDrainTimeout = default)
        )
        {
            _ = await started.TakeAsync(1, cancellationToken);
            await first.StopAsync(cancellationToken);
        }

        var sink = new Sink();
        await using var second = await StartConsumerAsync(sink, cancellationToken);

        _ = await Assert.That(await sink.TakeAsync(3, cancellationToken)).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Failed_item_is_moved_to_the_dead_letter_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sink = new Sink { Handle = static _ => throw new InvalidOperationException("boom") };
        await using var consumer = await StartConsumerAsync(sink, cancellationToken, o => o.MaxRetryCount = 0);

        await EnqueueAsync(consumer, cancellationToken, 7);

        var channel = await consumer.Connection.CreateChannelAsync(cancellationToken: cancellationToken);
        await using (channel)
        {
            var dead = await WaitForMessageAsync(channel, _queue + ".dead-letter", cancellationToken);
            _ = await Assert.That(Encoding.UTF8.GetString(dead.Body.Span)).IsEqualTo("""{"Id":7}""");
        }
    }

    [Test]
    public async Task Delayed_items_are_delivered_when_they_are_due(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken, b => b.UseDelay = true);
        var elapsed = Stopwatch.StartNew();

        await producer.Queue.EnqueueAsync(
            new QueueJob(1),
            new QueueEnqueueOptions { Delay = TimeSpan.FromSeconds(6) },
            cancellationToken
        );
        await producer.Queue.EnqueueAsync(
            new QueueJob(2),
            new QueueEnqueueOptions { Delay = TimeSpan.FromSeconds(3) },
            cancellationToken
        );
        await EnqueueAsync(producer, cancellationToken, 3);

        _ = await Assert.That(await sink.TakeAsync(3, cancellationToken)).IsEqualTo("3,2,1");
        // Well below the six seconds, so that a difference between the clocks cannot fail the test.
        _ = await Assert.That(elapsed.Elapsed).IsGreaterThan(TimeSpan.FromSeconds(4));
    }

    [Test]
    public async Task Strict_order_has_a_single_active_consumer(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var first = new Sink();
        var second = new Sink();
        await using var one = await StartConsumerAsync(first, cancellationToken, broker: b => b.StrictOrder = true);
        await using var producer = await StartProducerAsync(cancellationToken, b => b.StrictOrder = true);
        // The consumers subscribe in the background; the first one has to be the active one.
        await EnqueueAsync(producer, cancellationToken, 1);
        _ = await first.TakeAsync(1, cancellationToken);
        await using var two = await StartConsumerAsync(second, cancellationToken, broker: b => b.StrictOrder = true);
        await containerFixture.WaitForConsumersAsync(_queue, 2, cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 2, 3, 4);

        _ = await Assert.That(await first.TakeAsync(3, cancellationToken)).IsEqualTo("2,3,4");
        _ = await Assert.That(second.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Competing_consumers_share_the_items(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var gate = new SemaphoreSlim(0);
        var first = new Sink { Handle = token => gate.WaitAsync(token) };
        var second = new Sink();
        await using var one = await StartConsumerAsync(first, cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1);
        _ = await first.TakeAsync(1, cancellationToken);
        await using var two = await StartConsumerAsync(second, cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 2);

        _ = await Assert.That(await second.TakeAsync(1, cancellationToken)).IsEqualTo("2");
        _ = gate.Release();
    }

    [Test]
    public async Task Applications_that_disagree_on_strict_order_fail_at_startup(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var strict = await StartProducerAsync(cancellationToken, b => b.StrictOrder = true);

        _ = await Assert
            .That(async () => (await StartProducerAsync(cancellationToken)).Queue)
            .Throws<OperationInterruptedException>();
    }

    [Test]
    public async Task Deleted_queue_is_declared_again(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        await EnqueueAsync(consumer, cancellationToken, 1);
        _ = await sink.TakeAsync(1, cancellationToken);
        var channel = await consumer.Connection.CreateChannelAsync(cancellationToken: cancellationToken);
        await using (channel)
        {
            _ = await channel.QueueDeleteAsync(_queue, cancellationToken: cancellationToken);
            await WaitForConsumerAsync(consumer.Connection, _queue, cancellationToken);
        }

        await EnqueueAsync(consumer, cancellationToken, 2);

        _ = await Assert.That(await sink.TakeAsync(1, cancellationToken)).IsEqualTo("2");
    }

    private static async Task<BasicGetResult> WaitForMessageAsync(
        IChannel channel,
        string queue,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            if (await channel.BasicGetAsync(queue, autoAck: true, cancellationToken) is { } result)
            {
                return result;
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    // Asking for a queue that does not exist closes the channel, so every try has its own.
    private static async Task WaitForConsumerAsync(
        IConnection connection,
        string queue,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await using (channel)
            {
                try
                {
                    if ((await channel.QueueDeclarePassiveAsync(queue, cancellationToken)).ConsumerCount > 0)
                    {
                        return;
                    }
                }
                catch (OperationInterruptedException)
                {
                    // Not yet declared again.
                }
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    private Task<Application> StartConsumerAsync(
        Sink sink,
        CancellationToken cancellationToken,
        Action<QueueOptions<QueueJob>>? configure = null,
        Action<QueueBrokerOptions>? broker = null
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return StartAsync(
            x =>
                x.AddQueue<QueueJob, JobConsumer>(o =>
                {
                    _ = o.UseRabbitMq(b =>
                    {
                        b.QueueName = _queue;
                        broker?.Invoke(b);
                    });
                    configure?.Invoke(o);
                }),
            sink,
            cancellationToken
        );
    }

    private Task<Application> StartProducerAsync(
        CancellationToken cancellationToken,
        Action<QueueBrokerOptions>? broker = null
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return StartAsync(
            x =>
                x.AddQueue<QueueJob>(o =>
                    o.UseRabbitMq(b =>
                    {
                        b.QueueName = _queue;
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

        var factory = new ConnectionFactory
        {
            Uri = new Uri(containerFixture.ConnectionString),
            NetworkRecoveryInterval = TimeSpan.FromSeconds(1),
        };
        var connection = await factory.CreateConnectionAsync(cancellationToken);
        var services = new ServiceCollection();
        _ = services.AddLogging().AddSingleton(connection).AddSingleton(sink).AddPulse(configure);
        var application = new Application(services.BuildServiceProvider(validateScopes: true), connection);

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

    private sealed class Application(ServiceProvider services, IConnection connection) : IAsyncDisposable
    {
        public IServiceProvider Services => services;

        public IConnection Connection => connection;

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
            await connection.DisposeAsync();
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
