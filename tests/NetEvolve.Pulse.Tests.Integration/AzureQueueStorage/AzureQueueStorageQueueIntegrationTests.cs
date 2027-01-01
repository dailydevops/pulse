namespace NetEvolve.Pulse.Tests.Integration.AzureQueueStorage;

using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Azure.Storage.Queues;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Assertions.Extensions;
using TUnit.Core;

/// <summary>
/// Queues on Azurite. Every "application" is its own host with its own client.
/// </summary>
[ClassDataSource<AzuriteContainerFixture>(Shared = SharedType.PerTestSession)]
[TestGroup("AzureQueueStorage")]
[Timeout(300_000)]
public sealed class AzureQueueStorageQueueIntegrationTests(AzuriteContainerFixture containerFixture)
{
    private readonly string _queue = $"pulse-queue-{Guid.NewGuid():N}";

    private QueueClient Queue => CreateClient().GetQueueClient(_queue);

    private QueueClient DeadLetter => CreateClient().GetQueueClient($"{_queue}-dead-letter");

    // Azurite does not know the latest API version of the client yet.
    private QueueServiceClient CreateClient() =>
        new(containerFixture.ConnectionString, new QueueClientOptions(QueueClientOptions.ServiceVersion.V2025_11_05));

    [Test]
    public async Task Items_of_a_producer_are_consumed_by_another_application(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueuesAsync(cancellationToken);
        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken);

        await EnqueueAsync(producer, cancellationToken, 1, 2, 3, 4, 5);

        // The order is best effort.
        var received = (await sink.TakeAsync(5, cancellationToken)).Split(',').Order();
        _ = await Assert.That(string.Join(',', received)).IsEqualTo("1,2,3,4,5");
        await AssertEmptiedAsync(cancellationToken);
    }

    [Test]
    public async Task Shutdown_returns_unprocessed_items_to_the_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueuesAsync(cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1);
        var started = new Sink { Handle = static token => Task.Delay(Timeout.Infinite, token) };
        await using (
            var first = await StartConsumerAsync(started, cancellationToken, o => o.ShutdownDrainTimeout = default)
        )
        {
            _ = await started.TakeAsync(1, cancellationToken);
            await first.StopAsync(cancellationToken);
        }

        // Visible again right away, well before the visibility timeout of thirty seconds.
        var peeked = await Queue.PeekMessagesAsync(cancellationToken: cancellationToken);
        var body = Convert.FromBase64String(peeked.Value.Single().Body.ToString());
        _ = await Assert.That(Encoding.UTF8.GetString(body)).IsEqualTo("""{"Id":1}""");
    }

    [Test]
    public async Task Failed_item_is_moved_to_the_dead_letter_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueuesAsync(cancellationToken);
        var sink = new Sink { Handle = static _ => throw new InvalidOperationException("boom") };
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var consumer = await StartConsumerAsync(sink, cancellationToken, o =>
        {
            o.MaxRetryCount = 0;
            o.OnFailed = (_, _, _, _) =>
            {
                failed.SetResult();
                return Task.CompletedTask;
            };
        });

        await EnqueueAsync(consumer, cancellationToken, 7);

        await failed.Task.WaitAsync(cancellationToken);
        await AssertEmptiedAsync(cancellationToken);
        var dead = (await DeadLetter.ReceiveMessageAsync(cancellationToken: cancellationToken)).Value;
        var body = Encoding.UTF8.GetString(Convert.FromBase64String(dead.Body.ToString()));
        _ = await Assert.That(body).IsEqualTo("""{"Id":7}""");
    }

    [Test]
    public async Task Item_beyond_the_delivery_limit_is_moved_without_calling_the_consumer(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueuesAsync(cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken);
        await EnqueueAsync(producer, cancellationToken, 1);
        var started = new Sink { Handle = static token => Task.Delay(Timeout.Infinite, token) };
        await using (
            var first = await StartConsumerAsync(started, cancellationToken, o => o.ShutdownDrainTimeout = default)
        )
        {
            _ = await started.TakeAsync(1, cancellationToken);
            await first.StopAsync(cancellationToken);
        }

        // The return on shutdown counts, so this is the second delivery.
        var sink = new Sink();
        var failed = false;
        await using var second = await StartConsumerAsync(
            sink,
            cancellationToken,
            o =>
                o.OnFailed = (_, _, _, _) =>
                {
                    failed = true;
                    return Task.CompletedTask;
                },
            maxDeliveryCount: 1
        );

        await AssertEmptiedAsync(cancellationToken);

        var dead = (await DeadLetter.ReceiveMessageAsync(cancellationToken: cancellationToken)).Value;
        var body = Encoding.UTF8.GetString(Convert.FromBase64String(dead.Body.ToString()));
        _ = await Assert.That(body).IsEqualTo("""{"Id":1}""");
        _ = await Assert.That(sink.Count).IsEqualTo(0);
        _ = await Assert.That(failed).IsFalse();
    }

    [Test]
    public async Task Delayed_items_are_delivered_when_they_are_due(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueuesAsync(cancellationToken);
        var sink = new Sink();
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        await using var producer = await StartProducerAsync(cancellationToken, b => b.UseDelay = true);
        var elapsed = Stopwatch.StartNew();

        await producer.Queue.EnqueueAsync(
            new QueueJob(1),
            new QueueEnqueueOptions { Delay = TimeSpan.FromSeconds(8) },
            cancellationToken
        );
        await EnqueueAsync(producer, cancellationToken, 2);

        _ = await Assert.That(await sink.TakeAsync(2, cancellationToken)).IsEqualTo("2,1");
        _ = await Assert.That(elapsed.Elapsed).IsGreaterThan(TimeSpan.FromSeconds(6));
    }

    [Test]
    public async Task Consumer_that_outlasts_the_visibility_timeout_gets_the_item_once(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await CreateQueuesAsync(cancellationToken);
        var sink = new Sink { Handle = static token => Task.Delay(TimeSpan.FromSeconds(75), token) };
        await using var consumer = await StartConsumerAsync(sink, cancellationToken);
        // Competes for the item as soon as it becomes visible.
        var other = new Sink();
        await using var competitor = await StartConsumerAsync(other, cancellationToken);

        await EnqueueAsync(consumer, cancellationToken, 1);
        await Task.Delay(TimeSpan.FromSeconds(80), cancellationToken);

        _ = await Assert.That(sink.Count + other.Count).IsEqualTo(1);
        await AssertEmptiedAsync(cancellationToken);
    }

    [Test]
    public async Task Missing_queue_fails_at_startup_and_is_not_created(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(async () => (await StartProducerAsync(cancellationToken)).Queue)
            .Throws<InvalidOperationException>();

        _ = await Assert.That((await Queue.ExistsAsync(cancellationToken)).Value).IsFalse();
        _ = await Assert.That((await DeadLetter.ExistsAsync(cancellationToken)).Value).IsFalse();
    }

    [Test]
    public async Task Missing_dead_letter_queue_fails_at_startup_and_is_not_created(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Queue.CreateAsync(cancellationToken: cancellationToken);

        _ = await Assert
            .That(async () => (await StartConsumerAsync(new Sink(), cancellationToken)).Queue)
            .Throws<InvalidOperationException>();

        _ = await Assert.That((await DeadLetter.ExistsAsync(cancellationToken)).Value).IsFalse();
    }

    private async Task CreateQueuesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Queue.CreateAsync(cancellationToken: cancellationToken);
        _ = await DeadLetter.CreateAsync(cancellationToken: cancellationToken);
    }

    // Also counts invisible messages.
    private async Task AssertEmptiedAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        while ((await Queue.GetPropertiesAsync(cancellationToken)).Value.ApproximateMessagesCount != 0)
        {
            await Task.Delay(100, cancellationToken);
        }
    }

    private Task<Application> StartConsumerAsync(
        Sink sink,
        CancellationToken cancellationToken,
        Action<QueueOptions<QueueJob>>? configure = null,
        int maxDeliveryCount = 10
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return StartAsync(
            x =>
                x.AddQueue<QueueJob, JobConsumer>(o =>
                {
                    _ = o.UseAzureQueueStorage(b =>
                    {
                        b.QueueName = _queue;
                        b.MaxDeliveryCount = maxDeliveryCount;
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
                    o.UseAzureQueueStorage(b =>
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

        var client = CreateClient();
        var services = new ServiceCollection();
        _ = services.AddLogging().AddSingleton(client).AddSingleton(sink).AddPulse(configure);
        var application = new Application(services.BuildServiceProvider(validateScopes: true));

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

    private sealed class Application(ServiceProvider services) : IAsyncDisposable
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

        public ValueTask DisposeAsync() => services.DisposeAsync();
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
