namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;
using TUnit.Core;

/// <summary>
/// Start, shutdown and disposal of in-process queues.
/// </summary>
[TestGroup("Queues")]
public sealed class QueueShutdownTests
{
    [Test]
    public async Task Shutdown_DrainsEligibleItemsIncludingPartialBatches(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddBatchQueue<Job, BatchConsumer>());
        await host.EnqueueDelayedAsync(9, TimeSpan.FromHours(1), cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.EnqueueAsync([1, 2], cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1+2");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 1 item(s) of the queue of {typeof(Job)}.");
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Queue.EnqueueAsync(new Job(3), cancellationToken: cancellationToken)
        );
    }

    [Test]
    public async Task Shutdown_WithNothingPending_LogsNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.StartAsync(cancellationToken);
        await host.EnqueueAsync([1], cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        await host.StopAsync(cancellationToken);
        await host.StopAsync(cancellationToken);

        _ = await Assert
            .That(host.Log.Messages.Where(x => x.StartsWith("Discarded", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task Shutdown_DrainsItemsThatBecameDueBeforeTheStop(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueDelayedAsync(1, TimeSpan.FromSeconds(10), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await host.StartAsync(cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert
            .That(host.Log.Messages.Where(x => x.StartsWith("Discarded", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task Shutdown_WithoutAStartedHost_DiscardsAndLogs(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        await host.EnqueueAsync([1], cancellationToken);
        await host.EnqueueDelayedAsync(2, TimeSpan.FromSeconds(10), cancellationToken);

        await host.StopAsync(cancellationToken);

        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 2 item(s) of the queue of {typeof(Job)}.");
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.Queue.EnqueueAsync(new Job(3), cancellationToken: cancellationToken)
        );
    }

    [Test]
    public async Task Shutdown_AfterDrainTimeout_CancelsProcessing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        host.Recorder.OnConsume = static (_, token) => Task.Delay(Timeout.Infinite, token);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(4));
        _ = await Assert.That(stop.IsCompleted).IsFalse();
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await stop;

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 2 item(s) of the queue of {typeof(Job)}.");
    }

    [Test]
    public async Task Shutdown_WithUnlimitedDrainTimeout_WaitsForTheConsumer(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o => o.ShutdownDrainTimeout = TimeSpan.MaxValue)
        );
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, token) => gate.WaitAsync(token);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        _ = await Assert.That(stop.IsCompleted).IsFalse();
        _ = gate.Release(2);
        await stop;

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1,2");
        _ = await Assert
            .That(host.Log.Messages.Where(x => x.StartsWith("Discarded", StringComparison.Ordinal)))
            .IsEmpty();
    }

    [Test]
    public async Task Shutdown_WhenTheHostGivesUpWhileDraining_CancelsProcessing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        host.Recorder.OnConsume = static (_, token) => Task.Delay(Timeout.Infinite, token);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        using var hostLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var stop = Task.WhenAll(host.Services.GetServices<IHostedService>().Select(x => x.StopAsync(hostLimit.Token)));
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        await hostLimit.CancelAsync();
        await stop;

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 2 item(s) of the queue of {typeof(Job)}.");
    }

    [Test]
    public async Task Shutdown_WhenTheConsumerIgnoresCancellation_ReturnsWhenTheHostGivesUp(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, _) => gate.WaitAsync(CancellationToken.None);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        using var hostLimit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var stop = Task.WhenAll(host.Services.GetServices<IHostedService>().Select(x => x.StopAsync(hostLimit.Token)));
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        _ = await Assert.That(stop.IsCompleted).IsFalse();
        await hostLimit.CancelAsync();
        await stop;

        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 2 item(s) of the queue of {typeof(Job)}.");
        _ = gate.Release();
    }

    [Test]
    public async Task Shutdown_WhenTheConsumerCompletesDespiteCancellation_DoesNotStartTheNextItem(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, _) => gate.WaitAsync(CancellationToken.None);
        await host.EnqueueAsync([1, 2], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        _ = gate.Release();
        await stop;

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 1 item(s) of the queue of {typeof(Job)}.");
    }

    [Test]
    public async Task Shutdown_WhenTheConsumerTurnsCancellationIntoAnotherError_DoesNotRetry(
        CancellationToken cancellationToken
    )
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
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = async (_, _) =>
        {
            await gate.WaitAsync(CancellationToken.None);
            throw new InvalidOperationException("translated");
        };
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        _ = gate.Release();
        await stop;

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert.That(string.Join(',', failures)).IsEqualTo("");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 1 item(s) of the queue of {typeof(Job)}.");
        _ = await Assert.That(host.Log.Messages.Count()).IsEqualTo(1);
    }

    [Test]
    public async Task Shutdown_DuringARetryDelay_CancelsAfterTheDrainTimeout(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.RetryBaseDelay = TimeSpan.FromMinutes(1);
                o.OnFailed = (_, job, ex, _) =>
                {
                    failures.Enqueue($"{job.Id}:{ex.Message}");
                    return Task.CompletedTask;
                };
            })
        );
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromMinutes(1), cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await stop;

        _ = await Assert.That(host.Recorder.Ids).IsEqualTo("1");
        _ = await Assert.That(string.Join(',', failures)).IsEqualTo("");
        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 1 item(s) of the queue of {typeof(Job)}.");
    }

    [Test]
    public async Task Shutdown_DuringTheFailureCallback_CancelsIt(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var entered = new TaskCompletionSource();
        await using var host = TestHost.Create(c =>
            c.AddQueue<Job, Consumer>(o =>
            {
                o.MaxRetryCount = 0;
                o.OnFailed = (_, _, _, token) =>
                {
                    entered.SetResult();
                    return Task.Delay(Timeout.Infinite, token);
                };
            })
        );
        host.Recorder.OnConsume = static (job, _) =>
            job.Id == 1 ? throw new InvalidOperationException("boom") : Task.CompletedTask;
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await entered.Task.WaitAsync(cancellationToken);

        var stop = host.StopAsync(cancellationToken);
        await host.Time.WaitForTimerAsync(TimeSpan.FromSeconds(5), cancellationToken);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await stop;

        _ = await Assert.That(host.Log.Messages).Contains($"Discarded 1 item(s) of the queue of {typeof(Job)}.");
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
        host.Recorder.OnConsume = static (_, token) => Task.Delay(Timeout.Infinite, token);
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
        using var gate = new SemaphoreSlim(0);
        host.Recorder.OnConsume = (_, _) => gate.WaitAsync(CancellationToken.None);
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
        _ = gate.Release();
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
    public async Task Dispose_WithoutStop_CancelsTheRunningConsumer(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var canceled = new TaskCompletionSource();
        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());
        host.Recorder.OnConsume = async (_, token) =>
        {
            await using var registration = token.Register(canceled.SetResult);
            await Task.Delay(Timeout.Infinite, token);
        };
        await host.EnqueueAsync([1], cancellationToken);
        await host.StartAsync(cancellationToken);
        await host.Recorder.WaitForAsync(1, cancellationToken);

        await host.DisposeAsync();

        await canceled.Task.WaitAsync(cancellationToken);
    }

    [Test]
    public async Task Start_WithCanceledToken_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var host = TestHost.Create(c => c.AddQueue<Job, Consumer>());

        foreach (var service in host.Services.GetServices<IHostedService>())
        {
            _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                service.StartAsync(new CancellationToken(true))
            );
        }
    }
}
