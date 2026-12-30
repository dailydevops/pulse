namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Registration of queues and their separation from events.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueRegistrationTests
{
    [Test]
    public async Task SingleConsumer_NeverRunsTwoItemsAtTheSameTime(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        using var gate = new SemaphoreSlim(0);
        var running = 0;
        var peak = 0;
        host.Recorder.OnConsume = async (job, token) =>
        {
            peak = Math.Max(peak, Interlocked.Increment(ref running));
            await gate.WaitAsync(token);
            _ = Interlocked.Decrement(ref running);
        };
        await host.EnqueueAsync([1, 2, 3], cancellationToken);
        await host.StartAsync(cancellationToken);

        for (var i = 1; i <= 3; i++)
        {
            await host.Recorder.WaitForAsync(i, cancellationToken);
            _ = gate.Release();
        }

        _ = await Assert.That(peak).IsEqualTo(1);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Separation_PublishDoesNotEnqueueAndEnqueueDoesNotPublish(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
        {
            _ = c.AddQueue<Shared, SharedConsumer>();
            _ = c.Services.AddScoped<IEventHandler<Shared>, SharedEventHandler>();
        });
        await host.StartAsync(cancellationToken);
        await using var scope = host.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        await mediator.PublishAsync(new Shared { Id = "published" }, cancellationToken);
        await host
            .Services.GetRequiredService<IQueueHandler<Shared>>()
            .EnqueueAsync(new Shared { Id = "enqueued" }, cancellationToken: cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.StopAsync(cancellationToken);

        _ = await Assert
            .That(string.Join(',', host.Recorder.Entries.Order(StringComparer.Ordinal)))
            .IsEqualTo("event:published,queue:enqueued");
    }

    [Test]
    public async Task AddQueue_Twice_Throws() =>
        _ = await Assert
            .That(() => TestHost.Create(c => c.AddQueue<Job, Consumer>().AddBatchQueue<Job, BatchConsumer>()))
            .Throws<InvalidOperationException>();

    [Test]
    public async Task AddQueue_Twice_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() => TestHost.Create(c => c.AddQueue<Job, Consumer>().AddBatchQueue<Job, BatchConsumer>()))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task AddQueue_WithoutBuilder_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IMediatorBuilder builder = null!;

        _ = await Assert.That(() => builder.AddQueue<Job, Consumer>()).Throws<ArgumentNullException>();
        _ = await Assert.That(() => builder.AddBatchQueue<Job, BatchConsumer>()).Throws<ArgumentNullException>();
    }

    [Test]
    [Arguments(0)]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    public async Task AddQueue_WithInvalidOptions_Throws(int variant, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Action<BatchQueueOptions<Job>> invalid = variant switch
        {
            0 => o => o.Capacity = 0,
            1 => o => o.MaxRetryCount = -1,
            2 => o => o.RetryBaseDelay = TimeSpan.FromSeconds(-1),
            3 => o => o.BatchSize = 0,
            4 => o => o.BatchMaxWait = TimeSpan.FromSeconds(-1),
            _ => o => o.ShutdownDrainTimeout = TimeSpan.FromSeconds(-1),
        };

        _ = await Assert
            .That(() => TestHost.Create(c => c.AddBatchQueue<Job, BatchConsumer>(invalid)))
            .Throws<ArgumentOutOfRangeException>();
    }

    private sealed class Shared : IEvent
    {
        public string? CausationId { get; set; }

        public string? CorrelationId { get; set; }

        public string Id { get; init; } = string.Empty;

        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class SharedConsumer(Recorder recorder) : IQueueConsumer<Shared>
    {
        public Task ConsumeAsync(Shared item, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            recorder.Add($"queue:{item.Id}");
            return Task.CompletedTask;
        }
    }

    private sealed class SharedEventHandler(Recorder recorder) : IEventHandler<Shared>
    {
        public Task HandleAsync(Shared message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            recorder.Add($"event:{message.Id}");
            return Task.CompletedTask;
        }
    }
}
