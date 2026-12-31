namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Retries, dead letters and the queue interceptor pipeline.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueFailureTests
{
    [Test]
    public async Task Failure_IsRetriedThreeTimesWithDoublingDelaysThenReported(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.OnFailed = (_, job, ex, _) =>
                {
                    failures.Enqueue($"{job.Id}:{ex.Message}");
                    return Task.CompletedTask;
                };
            })
        );
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(2), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1");
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(3, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(4), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(3));
        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1,1");
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await host.Recorder.WaitForAsync(5, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1,1,1,2");
        _ = await Assert.That(string.Join(',', failures)).IsEqualTo("1:boom");
    }

    [Test]
    public async Task Failure_RetryDelayIsCappedAtOneHour(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.MaxRetryCount = 2;
                o.RetryBaseDelay = TimeSpan.FromMinutes(45);
            })
        );
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);

        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromMinutes(45), cancellationToken);
        host.Time.Advance(TimeSpan.FromMinutes(45));
        await host.Recorder.WaitForAsync(2, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromHours(1), cancellationToken);
        host.Time.Advance(TimeSpan.FromHours(1));
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1,1");
    }

    [Test]
    public async Task Failure_SucceedingRetry_IsNotReported(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.RetryBaseDelay = TimeSpan.Zero;
                o.OnFailed = (_, job, ex, _) =>
                {
                    failures.Enqueue($"{job.Id}:{ex.Message}");
                    return Task.CompletedTask;
                };
            })
        );
        var attempts = 0;
        host.Recorder.OnConsume = (_, _) =>
            ++attempts == 1 ? throw new InvalidOperationException("once") : Task.CompletedTask;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1,2");
        _ = await Assert.That(string.Join(',', failures)).IsEqualTo("");
        _ = await Assert
            .That(host.Log.Messages)
            .Contains($"Attempt for a queue of {typeof(Job)} failed, retry 1 of 3.");
    }

    [Test]
    public async Task Failure_WithoutCallback_IsLoggedAndDiscarded(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.MaxRetryCount = 0));
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
        _ = await Assert.That(host.Log.Messages).Contains($"Giving up on an item of the queue of {typeof(Job)}.");
    }

    [Test]
    public async Task Failure_ByAForeignCancellation_IsRetried(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>(o => o.RetryBaseDelay = TimeSpan.Zero));
        var attempts = 0;
        // For example an HttpClient timeout: canceled, but not by the queue.
        host.Recorder.OnConsume = (_, _) =>
            ++attempts == 1 ? throw new OperationCanceledException() : Task.CompletedTask;
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,1");
    }

    [Test]
    public async Task Failure_OfTheCallback_IsLoggedAndTheQueueContinues(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.MaxRetryCount = 0;
                o.OnFailed = (_, _, _, _) => throw new InvalidOperationException("callback");
            })
        );
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
        _ = await Assert
            .That(host.Log.Messages)
            .Contains($"The failure callback of the queue of {typeof(Job)} failed.");
    }

    [Test]
    public async Task Failure_CallbackReceivesAScopedServiceProvider(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var resolved = new TaskCompletionSource<bool>();
        await using var host = TestHost.Create(c =>
        {
            _ = c.Services.AddScoped<ScopedService>();
            _ = c.AddQueue<Job, Consumer>(o =>
            {
                o.MaxRetryCount = 0;
                o.OnFailed = (provider, _, _, _) =>
                {
                    resolved.SetResult(provider.GetService<ScopedService>() is not null);
                    return Task.CompletedTask;
                };
            });
        });
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);

        _ = await Assert.That(await resolved.Task.WaitAsync(cancellationToken)).IsTrue();
    }

    [Test]
    public async Task Failure_UnresolvableConsumer_IsReported(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var failed = new TaskCompletionSource<Exception>();
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, ConsumerWithMissingDependency>(o =>
            {
                o.MaxRetryCount = 0;
                o.OnFailed = (_, _, ex, _) =>
                {
                    failed.SetResult(ex);
                    return Task.CompletedTask;
                };
            })
        );
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);

        _ = await Assert.That(await failed.Task.WaitAsync(cancellationToken)).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task EveryAttempt_UsesANewScope(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scopes = new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        await using var host = TestHost.Create(c =>
        {
            _ = c.Services.AddScoped<ScopedService>();
            _ = c.Services.AddScoped<IQueueInterceptor<Job>>(p => new DelegateInterceptor(
                (item, next, token) =>
                {
                    scopes.Enqueue(p.GetRequiredService<ScopedService>().Id);
                    return next(item, token);
                }
            ));
            _ = c.AddQueue<Job, Consumer>(o => o.RetryBaseDelay = TimeSpan.Zero);
        });
        var attempts = 0;
        host.Recorder.OnConsume = (_, _) =>
            ++attempts == 1 ? throw new InvalidOperationException("once") : Task.CompletedTask;
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(2, cancellationToken);

        _ = await Assert.That(scopes.Distinct().Count()).IsEqualTo(2);
    }

    [Test]
    public async Task Interceptors_WrapEveryAttemptInRegistrationOrder(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var innerCalls = 0;
        await using var host = TestHost.Create(c =>
        {
            _ = c.AddQueue<Job, Consumer>(o => o.RetryBaseDelay = TimeSpan.Zero);
            _ = c
                .Services.AddSingleton<IQueueInterceptor<Job>>(p => new DelegateInterceptor(
                    (item, next, token) =>
                    {
                        p.GetRequiredService<Recorder>().Add($"outer:{item.Id}");
                        return next(item, token);
                    }
                ))
                .AddSingleton<IQueueInterceptor<Job>>(p => new DelegateInterceptor(
                    (item, next, token) =>
                    {
                        p.GetRequiredService<Recorder>().Add($"inner:{item.Id}");
                        return ++innerCalls == 1
                            ? throw new InvalidOperationException("interceptor")
                            : next(item, token);
                    }
                ));
        });
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(5, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("outer:1,inner:1,outer:1,inner:1,1");
    }

    [Test]
    public async Task Interceptor_CanReplaceTheItem(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
        {
            _ = c.AddQueue<Job, Consumer>();
            _ = c.Services.AddSingleton<IQueueInterceptor<Job>>(
                new DelegateInterceptor((_, next, token) => next(new Job(7), token))
            );
        });
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("7");
    }

    [Test]
    public async Task Interceptor_NotCallingNext_SkipsTheConsumerWithoutRetry(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
        {
            _ = c.AddQueue<Job, Consumer>();
            _ = c.Services.AddSingleton<IQueueInterceptor<Job>>(p => new DelegateInterceptor(
                (item, next, token) =>
                {
                    p.GetRequiredService<Recorder>().Add($"seen:{item.Id}");
                    return item.Id == 1 ? Task.CompletedTask : next(item, token);
                }
            ));
        });
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(3, cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("seen:1,seen:2,2");
    }

    private sealed class ScopedService
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private sealed class ConsumerWithMissingDependency(ScopedService dependency) : IQueueConsumer<Job>
    {
        public Task ConsumeAsync(Job item, CancellationToken cancellationToken = default) =>
            Task.FromResult(dependency);
    }

    private sealed class DelegateInterceptor(
        Func<Job, Func<Job, CancellationToken, Task>, CancellationToken, Task> handle
    ) : IQueueInterceptor<Job>
    {
        public Task HandleAsync(
            Job item,
            Func<Job, CancellationToken, Task> handler,
            CancellationToken cancellationToken = default
        ) => handle(item, handler, cancellationToken);
    }
}
