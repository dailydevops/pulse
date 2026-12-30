namespace NetEvolve.Pulse.Tests.Unit.Queues;

using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Unit tests for in-process queues.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueTests
{
    [Test]
    public async Task Fifo_ProcessesItemsInArrivalOrder(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueAsync([1, 2, 3], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2,3");
    }

    [Test]
    public async Task Lifo_ProcessesNewestItemsFirst(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.UseLifo()));
        await host.EnqueueAsync([1, 2, 3], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2,1");
    }

    [Test]
    public async Task Delayed_ItemsBecomeEligibleAtDueTime(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.StartAsync(cancellationToken);

        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.Queue.EnqueueAsync(
            new Job(2),
            new QueueEnqueueOptions { DueAt = host.Time.GetUtcNow().AddSeconds(5) },
            cancellationToken
        );
        await host.Queue.EnqueueAsync(
            new Job(3),
            new QueueEnqueueOptions { DueAt = host.Time.GetUtcNow().AddSeconds(-5) },
            cancellationToken
        );

        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.AdvanceAsync(TimeSpan.FromSeconds(4), cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3");

        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2");

        await host.AdvanceAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2,1");
    }

    [Test]
    public async Task Delayed_DueItem_KeepsItsEnqueuePosition(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        await host.EnqueueAsync([2], cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
    }

    [Test]
    public async Task Delayed_WithInvalidOptions_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(-1), cancellationToken)
        );
        _ = await Assert.ThrowsAsync<ArgumentException>(() =>
            host.Queue.EnqueueAsync(
                new Job(1),
                new QueueEnqueueOptions { Delay = TimeSpan.Zero, DueAt = DateTimeOffset.UnixEpoch }
            )
        );
    }

    [Test]
    public async Task Deduplication_CollapsesPendingItemsWithSameKey(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.DeduplicationKey = j => $"{j.Id % 2}")
        );
        await host.EnqueueAsync([1, 2, 3, 4], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.EnqueueAsync([5], cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2,5");
    }

    [Test]
    public async Task CustomProcessor_SelectsTheNextItem_AndSurvivesItsOwnFailure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.UseProcessor<HighestIdProcessor>())
        );
        await host.EnqueueAsync([2, 3, 1], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("3,2,1");
    }

    [Test]
    public async Task Interceptors_WrapEveryAttemptInRegistrationOrder(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
        {
            _ = c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                o.MaxRetryCount = 1;
                o.RetryBaseDelay = TimeSpan.Zero;
            });
            _ = c
                .Services.AddSingleton<IQueueInterceptor<Job>>(p => new Interceptor(p, "outer", false))
                .AddSingleton<IQueueInterceptor<Job>>(p => new Interceptor(p, "inner", true));
        });
        await host.EnqueueAsync([1, 2], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(5, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("outer:2,inner:2,outer:2,inner:2,1+2");
    }

    [Test]
    public async Task Batch_HandsOverFullBatchesImmediatelyAndRestAfterMaxWait(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddBatchQueue<Job, BatchConsumer>(o =>
            {
                o.BatchSize = 2;
                o.BatchMaxWait = TimeSpan.FromSeconds(5);
            })
        );
        await host.EnqueueAsync([1, 2, 3], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.AdvanceAsync(TimeSpan.FromSeconds(4), cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");

        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2,3");
    }

    [Test]
    public async Task Full_WithReject_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 1;
                o.FullMode = QueueFullMode.Reject;
            })
        );
        await host.EnqueueAsync([1], cancellationToken);

        _ = await Assert.ThrowsAsync<QueueFullException>(() =>
            host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken)
        );
    }

    [Test]
    public async Task Full_WithDropOldest_DiscardsOldestItem(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.Capacity = 2;
                o.FullMode = QueueFullMode.DropOldest;
                o.DeduplicationKey = j => $"{j.Id}";
            })
        );
        await host.EnqueueAsync([1, 2, 3], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.EnqueueAsync([1], cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("2,3,1");
    }

    [Test]
    public async Task Full_WithWait_BlocksProducerUntilThereIsRoom(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.Capacity = 1));
        await host.EnqueueAsync([1], cancellationToken);

        var blocked = host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken);
        _ = await Assert.That(blocked.IsCompleted).IsFalse();

        await host.StartAsync(cancellationToken);
        await blocked;
        await host.Recorder.WaitForAsync(2, cancellationToken);
    }

    [Test]
    public async Task Full_WithWait_CanBeCanceled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.Capacity = 1));
        await host.EnqueueAsync([1], cancellationToken);
        using var cts = new CancellationTokenSource();

        var blocked = host.Queue.EnqueueAsync(new Job(2), cancellationToken: cts.Token);
        await cts.CancelAsync();

        _ = await Assert.That(blocked).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task Enqueue_WithCanceledToken_DoesNotAcceptItem(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            host.Queue.EnqueueAsync(new Job(1), cancellationToken: new CancellationToken(true))
        );
    }

    [Test]
    public async Task Failure_IsRetriedWithBackoffThenReported(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var failed = new TaskCompletionSource<(int, string)>();
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.MaxRetryCount = 2;
                o.OnFailed = (_, job, ex, _) =>
                {
                    failed.SetResult((job.Id, ex.Message));
                    return Task.CompletedTask;
                };
            })
        );
        host.Recorder.Fail = job => job.Id == 1;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1");
        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        await host.Recorder.WaitForAsync(4, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1,1,2");
        _ = await Assert.That(await failed.Task).IsEqualTo((1, "boom"));
    }

    [Test]
    public async Task Failure_InFailureCallback_DoesNotStopTheWorker(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.MaxRetryCount = 0;
                o.OnFailed = (_, _, _, _) => throw new InvalidOperationException("callback");
            })
        );
        host.Recorder.Fail = job => job.Id == 1;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Recorder.WaitForAsync(2, cancellationToken);
    }

    [Test]
    public async Task Shutdown_DrainsEligibleItemCollectionIncludingPartialBatches(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddBatchQueue<Job, BatchConsumer>());
        await host.EnqueueDelayedAsync(9, TimeSpan.FromHours(1), cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.EnqueueAsync([1, 2], cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Queue.EnqueueAsync(new Job(3), cancellationToken: cancellationToken)
        );
    }

    [Test]
    public async Task Shutdown_AfterDrainTimeout_CancelsProcessing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        host.Recorder.Block = true;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.AdvanceAsync(TimeSpan.FromSeconds(4), cancellationToken);
        _ = await Assert.That(stop.IsCompleted).IsFalse();
        await host.AdvanceAsync(TimeSpan.FromSeconds(1), cancellationToken);
        await stop.WaitAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
    }

    [Test]
    public async Task Shutdown_WithZeroDrainTimeout_DiscardsEverythingAndLogsTheCount(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.ShutdownDrainTimeout = TimeSpan.Zero)
        );
        host.Recorder.Block = true;
        await host.EnqueueDelayedAsync(9, TimeSpan.FromHours(1), cancellationToken);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 3 item(s) of the queue of {typeof(Job)}.");
    }

    [Test]
    public async Task Shutdown_WhenTheHostIsOutOfTime_DiscardsWithoutWaiting(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        host.Recorder.Block = true;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        // Not through the helper, which observes the token itself.
        foreach (var service in host.Services.GetServices<IHostedService>())
        {
            await service.StopAsync(new CancellationToken(true));
        }

        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 2 item(s) of the queue of {typeof(Job)}.");
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Queue.EnqueueAsync(new Job(3), cancellationToken: cancellationToken)
        );
    }

    [Test]
    public async Task Shutdown_ReleasesWaitingProducer(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.Capacity = 1));
        await host.EnqueueAsync([1], cancellationToken);
        var blocked = host.Queue.EnqueueAsync(new Job(2), cancellationToken: cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(blocked).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task SingleConsumer_DoesNotStartTheNextItemBeforeTheCurrentOneFinished(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        host.Recorder.Block = true;
        await host.EnqueueAsync([1, 2], cancellationToken);

        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        await Task.Delay(100, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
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

    private sealed record Job(int Id);

    private sealed class Shared : IEvent
    {
        public string? CausationId { get; set; }

        public string? CorrelationId { get; set; }

        public string Id { get; init; } = string.Empty;

        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class Recorder : IDisposable
    {
        private readonly SemaphoreSlim _signal = new(0);
        private int _seen;

        public ConcurrentQueue<string> Entries { get; } = new();

        public string Ids => string.Join(',', Entries);

        public Func<Job, bool> Fail { get; set; } = _ => false;

        public bool Block { get; set; }

        public void Dispose() => _signal.Dispose();

        public void Add(string entry)
        {
            Entries.Enqueue(entry);
            _ = _signal.Release();
        }

        public async Task WaitForAsync(int total, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (; _seen < total; _seen++)
            {
                if (!await _signal.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken))
                {
                    throw new TimeoutException($"Expected {total} entries, got '{Ids}'.");
                }
            }
        }
    }

    private sealed class Consumer(Recorder recorder) : IQueueConsumer<Job>
    {
        public async Task ConsumeAsync(Job item, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            recorder.Add($"{item.Id}");

            if (recorder.Block)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (recorder.Fail(item))
            {
                throw new InvalidOperationException("boom");
            }
        }
    }

    private sealed class BatchConsumer(Recorder recorder) : IQueueBatchConsumer<Job>
    {
        public Task ConsumeAsync(IReadOnlyList<Job> items, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            recorder.Add(string.Join('+', items.Select(x => x.Id)));
            return Task.CompletedTask;
        }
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

    private sealed class HighestIdProcessor : QueueProcessor<Job>
    {
        private bool _failed;

        protected internal override QueuedItem<Job> SelectNext(EligibleItemCollection<Job> items)
        {
            if (!_failed)
            {
                _failed = true;
                throw new InvalidOperationException("processor");
            }

            return items.MaxBy(x => x.Item.Id)!;
        }
    }

    private sealed class Interceptor(IServiceProvider services, string name, bool failOnce) : IQueueInterceptor<Job>
    {
        private bool _fail = failOnce;

        public Task HandleAsync(
            IReadOnlyList<Job> items,
            Func<IReadOnlyList<Job>, CancellationToken, Task> next,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            services.GetRequiredService<Recorder>().Add($"{name}:{items.Count}");

            if (_fail)
            {
                _fail = false;
                throw new InvalidOperationException("interceptor");
            }

            return next(items, cancellationToken);
        }
    }

    private sealed class CapturingLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Enqueue(formatter(state, exception));

        public void Dispose() { }
    }

    private sealed class TestHost : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;

        private TestHost(ServiceProvider provider) => _provider = provider;

        public IServiceProvider Services => _provider;

        public FakeTimeProvider Time => (FakeTimeProvider)_provider.GetRequiredService<TimeProvider>();

        public Recorder Recorder => _provider.GetRequiredService<Recorder>();

        public CapturingLog Log => _provider.GetRequiredService<CapturingLog>();

        public Task EnqueueDelayedAsync(int id, TimeSpan delay, CancellationToken cancellationToken) =>
            Queue.EnqueueAsync(new Job(id), new QueueEnqueueOptions { Delay = delay }, cancellationToken);

        public IQueueHandler<Job> Queue => _provider.GetRequiredService<IQueueHandler<Job>>();

        public static TestHost Create(Action<IMediatorBuilder> configure)
        {
            var services = new ServiceCollection();
            _ = services
                .AddSingleton<CapturingLog>()
                .AddSingleton<ILoggerProvider>(p => p.GetRequiredService<CapturingLog>())
                .AddLogging()
                .AddSingleton<TimeProvider>(new FakeTimeProvider())
                .AddSingleton<Recorder>()
                .AddPulse(configure);
            return new TestHost(services.BuildServiceProvider(validateScopes: true));
        }

        public async Task EnqueueAsync(int[] ids, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var id in ids)
            {
                await Queue.EnqueueAsync(new Job(id), cancellationToken: cancellationToken);
            }
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var service in _provider.GetServices<IHostedService>())
            {
                await service.StartAsync(cancellationToken);
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var service in _provider.GetServices<IHostedService>())
            {
                await service.StopAsync(cancellationToken);
            }
        }

        // The workers need real time to arm their fake timers before and to react after the clock moves.
        public async Task AdvanceAsync(TimeSpan by, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Delay(100, cancellationToken);
            Time.Advance(by);
            await Task.Delay(100, cancellationToken);
        }

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }
}
