namespace NetEvolve.Pulse.Tests.Unit.Outbox;

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Interceptors;
using NetEvolve.Pulse.Outbox;
using NetEvolve.Pulse.Tests.Unit.Interceptors;
using TUnit.Core;
using TUnit.Mocks;

/// <summary>
/// Unit tests for <see cref="OutboxProcessorHostedService"/>.
/// Tests constructor validation, message processing logic, and error handling.
/// </summary>
[TestGroup("Outbox")]
public sealed class OutboxProcessorHostedServiceTests
{
    [Test]
    public async Task Constructor_WithNullScopeFactory_ThrowsArgumentNullException()
    {
        IServiceScopeFactory? scopeFactory = null;
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions());
        var logger = CreateLogger();

        _ = Assert.Throws<ArgumentNullException>("scopeFactory", () =>
            _ = new OutboxProcessorHostedService(
                scopeFactory!,
                transport,
                CreateLifetime(),
                options,
                logger,
                TimeProvider.System
            )
        );
    }

    [Test]
    public async Task Constructor_WithNullTransport_ThrowsArgumentNullException()
    {
        using var repository = new InMemoryOutboxRepository();
        IMessageTransport? transport = null;
        var options = Options.Create(new OutboxProcessorOptions());
        var logger = CreateLogger();

        _ = Assert.Throws<ArgumentNullException>("transport", () =>
            _ = new OutboxProcessorHostedService(
                CreateScopeFactory(repository),
                transport!,
                CreateLifetime(),
                options,
                logger,
                TimeProvider.System
            )
        );
    }

    [Test]
    public async Task Constructor_WithNullOptions_ThrowsArgumentNullException()
    {
        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        IOptions<OutboxProcessorOptions>? options = null;
        var logger = CreateLogger();

        _ = Assert.Throws<ArgumentNullException>("options", () =>
            _ = new OutboxProcessorHostedService(
                CreateScopeFactory(repository),
                transport,
                CreateLifetime(),
                options!,
                logger,
                TimeProvider.System
            )
        );
    }

    [Test]
    public async Task Constructor_WithNullLogger_ThrowsArgumentNullException()
    {
        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions());
        ILogger<OutboxProcessorHostedService>? logger = null;

        _ = Assert.Throws<ArgumentNullException>("logger", () =>
            _ = new OutboxProcessorHostedService(
                CreateScopeFactory(repository),
                transport,
                CreateLifetime(),
                options,
                logger!,
                TimeProvider.System
            )
        );
    }

    [Test]
    public async Task Constructor_WithNullLifetime_ThrowsArgumentNullException()
    {
        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        IHostApplicationLifetime? lifetime = null;
        var options = Options.Create(new OutboxProcessorOptions());
        var logger = CreateLogger();

        _ = Assert.Throws<ArgumentNullException>("lifetime", () =>
            _ = new OutboxProcessorHostedService(
                CreateScopeFactory(repository),
                transport,
                lifetime!,
                options,
                logger,
                TimeProvider.System
            )
        );
    }

    [Test]
    public async Task Constructor_WithNullTimeProvider_ThrowsArgumentNullException()
    {
        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions());
        var logger = CreateLogger();
        TimeProvider? timeProvider = null;

        _ = Assert.Throws<ArgumentNullException>("timeProvider", () =>
            _ = new OutboxProcessorHostedService(
                CreateScopeFactory(repository),
                transport,
                CreateLifetime(),
                options,
                logger,
                timeProvider!
            )
        );
    }

    [Test]
    public async Task Constructor_WithValidParameters_CreatesInstance()
    {
        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions());
        var logger = CreateLogger();

        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        _ = await Assert.That(service).IsNotNull();
    }

    [Test]
    public async Task StartAsync_WithCancellationToken_StartsProcessing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await service.StartAsync(cts.Token).ConfigureAwait(false);

        // Wait deterministically for the first poll instead of a fixed delay, which is flaky
        // under CI load (the polling loop may not fire within a short margin).
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForPollAsync(1, timeoutCts.Token).ConfigureAwait(false);

        await cts.CancelAsync().ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Test passes if no exceptions thrown - verify the service started by checking poll count
        _ = await Assert.That(repository.GetPendingCallCount).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task StopAsync_WhenRunning_StopsGracefully(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await service.StartAsync(cts.Token).ConfigureAwait(false);

        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForPollAsync(1, timeoutCts.Token).ConfigureAwait(false);

        await cts.CancelAsync().ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Test passes if no exceptions thrown during graceful shutdown
        _ = await Assert.That(repository.GetPendingCallCount).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task ExecuteAsync_WithPendingMessages_ProcessesAndCompletesMessages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Add a pending message
        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.SentMessages).HasSingleItem();
            _ = await Assert.That(transport.SentMessages[0].Id).IsEqualTo(message.Id);
            _ = await Assert.That(repository.CompletedMessageIds).Contains(message.Id);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithMultipleMessages_ProcessesAllMessages(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Add multiple messages
        var message1 = CreateMessage();
        var message2 = CreateMessage();
        var message3 = CreateMessage();
        await repository.AddAsync(message1, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(message2, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(message3, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(3, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.SentMessages).Count().IsEqualTo(3);
            _ = await Assert.That(repository.CompletedMessageIds).Count().IsEqualTo(3);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithNoMessages_WaitsForPollingInterval(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(200) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        await service.StartAsync(cts.Token).ConfigureAwait(false);
        await Task.Delay(1000, cancellationToken).ConfigureAwait(false);

        await cts.CancelAsync().ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Should have polled at least twice
        _ = await Assert.That(repository.GetPendingCallCount).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task ExecuteAsync_WithTransportFailure_MarksMessageAsFailed(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 3 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.FailedMessageIds).Contains(message.Id);
    }

    [Test]
    public async Task ExecuteAsync_WithExceededRetries_MovesToDeadLetter(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 2 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Add a message that has already been retried once
        var message = CreateMessage();
        message.RetryCount = 1; // One retry already attempted
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.DeadLetterMessageIds).Contains(message.Id);
    }

    [Test]
    public async Task ExecuteAsync_WithRetryFetchedAsFailed_MovesToDeadLetterOnLastAttempt(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 2 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        // First attempt fails (RetryCount 0 -> 1, Status Failed). The retry is only reachable through
        // GetFailedForRetryAsync (RetryCount < max) and must then dead-letter (RetryCount + 1 >= max).
        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(repository.DeadLetterMessageIds).IsEquivalentTo([message.Id]);
            _ = await Assert.That(repository.FailedMessageIds).IsEquivalentTo([message.Id]);
            _ = await Assert.That(repository.CompletedMessageIds).IsEmpty();
            _ = await Assert.That(message.Status).IsEqualTo(OutboxMessageStatus.DeadLetter);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithTransientFailure_RetriesAndSucceeds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: 1); // Fail once, then succeed
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 3 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Message should eventually be completed after retry
        _ = await Assert.That(repository.CompletedMessageIds).Contains(message.Id);
    }

    [Test]
    public async Task ExecuteAsync_WithBatchSendingEnabled_SendsInBatch(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), EnableBatchSending = true }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message1 = CreateMessage();
        var message2 = CreateMessage();
        await repository.AddAsync(message1, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(message2, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.BatchSendCallCount).IsGreaterThanOrEqualTo(1);
            _ = await Assert.That(repository.CompletedMessageIds).Count().IsEqualTo(2);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithBatchSendingFailure_MarkAsFailedForRetry(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new BatchFailingMessageTransport();
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), EnableBatchSending = true }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message1 = CreateMessage();
        var message2 = CreateMessage();
        await repository.AddAsync(message1, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(message2, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        // Wait until at least 2 messages have been marked (failed or dead-letter) instead of
        // relying on a fixed delay, which is unreliable under CI thread-pool saturation.
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);

        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Verify that batch send was not followed by individual send (no fallback to ProcessIndividuallyAsync)
        // Messages should be marked as failed or deadlettered (depending on retry cycles that ran),
        // but NOT sent individually since we're testing that the fallback was removed.
        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.IndividualSendCallCount).IsEqualTo(0);
            _ = await Assert.That(repository.CompletedMessageIds).Count().IsEqualTo(0);
            // Messages should be in either Failed or DeadLetter based on how many cycles ran
            var totalMarked = repository.FailedMessageIds.Count + repository.DeadLetterMessageIds.Count;
            _ = await Assert.That(totalMarked).IsGreaterThanOrEqualTo(2);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithBatchSize_RespectsLimit(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), BatchSize = 2 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Add more messages than batch size
        for (var i = 0; i < 5; i++)
        {
            await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);
        }

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // First batch should have processed 2 messages
        _ = await Assert.That(repository.LastBatchSizeRequested).IsEqualTo(2);
    }

    [Test]
    public async Task ExecuteAsync_WithPerEventTypeMaxRetryCount_UsesOverrideForMatchingEventType(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                MaxRetryCount = 5, // Global: 5 delivery attempts
                EventTypeOverrides =
                {
                    [typeof(CriticalEvent)] = new OutboxEventTypeOptions { MaxRetryCount = 1 }, // Override: 1 attempt, no retry
                },
            }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Message of type CriticalEvent should use override (MaxRetryCount = 1)
        var message = CreateMessage(typeof(CriticalEvent));
        message.RetryCount = 0; // First attempt
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // With MaxRetryCount=1, retryCount+1 (1) >= 1, so it should be dead-lettered
        _ = await Assert.That(repository.DeadLetterMessageIds).Contains(message.Id);
    }

    [Test]
    public async Task ExecuteAsync_WithOverrideAboveGlobal_RetriesUpToOverride(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                MaxRetryCount = 3,
                EventTypeOverrides = { [typeof(CriticalEvent)] = new OutboxEventTypeOptions { MaxRetryCount = 10 } },
            }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var critical = CreateMessage(typeof(CriticalEvent));
        var regular = CreateMessage();
        await repository.AddAsync(critical, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(regular, cancellationToken).ConfigureAwait(false);

        // 10 attempts for the override (9 failed + 1 dead letter) and 3 for the global limit (2 failed + 1 dead letter).
        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(13, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(repository.DeadLetterMessageIds).IsEquivalentTo([critical.Id, regular.Id]);
            _ = await Assert.That(repository.FailedMessageIds.Count(id => id == critical.Id)).IsEqualTo(9);
            _ = await Assert.That(repository.FailedMessageIds.Count(id => id == regular.Id)).IsEqualTo(2);
            _ = await Assert.That(critical.Status).IsEqualTo(OutboxMessageStatus.DeadLetter);
            _ = await Assert.That(regular.Status).IsEqualTo(OutboxMessageStatus.DeadLetter);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithoutOverrides_FetchesFailedWithGlobalMax(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 4 }
        );
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            new InMemoryMessageTransport(),
            CreateLifetime(),
            options,
            CreateLogger(),
            TimeProvider.System
        );

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForFailedFetchAsync(timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.LastMaxRetryCountRequested).IsEqualTo(4);
    }

    [Test]
    public async Task ExecuteAsync_WithOverrides_FetchesFailedWithLargestMax(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                MaxRetryCount = 3,
                EventTypeOverrides =
                {
                    [typeof(CriticalEvent)] = new OutboxEventTypeOptions { MaxRetryCount = 10 },
                    [typeof(BatchEvent)] = new OutboxEventTypeOptions { MaxRetryCount = 1 },
                    [typeof(SlowEvent)] = new OutboxEventTypeOptions { ProcessingTimeout = TimeSpan.FromSeconds(1) },
                },
            }
        );
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            new InMemoryMessageTransport(),
            CreateLifetime(),
            options,
            CreateLogger(),
            TimeProvider.System
        );

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForFailedFetchAsync(timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.LastMaxRetryCountRequested).IsEqualTo(10);
    }

    [Test]
    public async Task ExecuteAsync_WithPerEventTypeProcessingTimeout_UsesOverride(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new SlowMessageTransport(delay: TimeSpan.FromSeconds(5)); // Much larger than the override timeout to avoid timer-jitter flakiness
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                ProcessingTimeout = TimeSpan.FromSeconds(30), // Global: plenty of time
                MaxRetryCount = 1,
                EventTypeOverrides =
                {
                    [typeof(SlowEvent)] = new OutboxEventTypeOptions
                    {
                        ProcessingTimeout = TimeSpan.FromMilliseconds(50), // Override: very short timeout
                    },
                },
            }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // SlowEvent message should time out and be marked as failed/dead-lettered
        var message = CreateMessage(typeof(SlowEvent));
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            // The message should not have been sent successfully
            _ = await Assert.That(transport.SentMessages).IsEmpty();
            // MaxRetryCount=1 means the first timeout should move directly to dead-letter.
            _ = await Assert.That(repository.DeadLetterMessageIds).Contains(message.Id);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithPerEventTypeBatchSending_UsesOverrideForMatchingEventType(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                EnableBatchSending = false, // Global: individual sending
                EventTypeOverrides =
                {
                    [typeof(BatchEvent)] = new OutboxEventTypeOptions { EnableBatchSending = true },
                },
            }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Add two messages of the overridden type: should be batch-sent
        var message1 = CreateMessage(typeof(BatchEvent));
        var message2 = CreateMessage(typeof(BatchEvent));
        await repository.AddAsync(message1, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(message2, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.BatchSendCallCount).IsGreaterThanOrEqualTo(1);
            _ = await Assert.That(repository.CompletedMessageIds).Count().IsGreaterThanOrEqualTo(2);
        }
    }

    [Test]
    public async Task OutboxEventTypeOptions_WithNoOverrides_UsesGlobalDefaults()
    {
        var globalOptions = new OutboxProcessorOptions
        {
            BatchSize = 50,
            PollingInterval = TimeSpan.FromSeconds(10),
            MaxRetryCount = 5,
            ProcessingTimeout = TimeSpan.FromSeconds(60),
            EnableBatchSending = true,
        };

        using (Assert.Multiple())
        {
            _ = await Assert.That(globalOptions.GetEffectiveMaxRetryCount(typeof(TestOutboxEvent))).IsEqualTo(5);
            _ = await Assert
                .That(globalOptions.GetEffectiveProcessingTimeout(typeof(TestOutboxEvent)))
                .IsEqualTo(TimeSpan.FromSeconds(60));
            _ = await Assert.That(globalOptions.GetEffectiveEnableBatchSending(typeof(TestOutboxEvent))).IsTrue();
        }
    }

    [Test]
    public async Task OutboxEventTypeOptions_WithPartialOverride_MergesWithGlobalDefaults()
    {
        var globalOptions = new OutboxProcessorOptions
        {
            MaxRetryCount = 5,
            ProcessingTimeout = TimeSpan.FromSeconds(60),
            EnableBatchSending = false,
            EventTypeOverrides =
            {
                [typeof(PriorityEvent)] = new OutboxEventTypeOptions
                {
                    MaxRetryCount = 10, // Only override MaxRetryCount
                    EnableBatchSending = true, // Override batch sending for this type
                    // ProcessingTimeout left as null -> uses global
                },
            },
        };

        using (Assert.Multiple())
        {
            _ = await Assert.That(globalOptions.GetEffectiveMaxRetryCount(typeof(PriorityEvent))).IsEqualTo(10);
            _ = await Assert
                .That(globalOptions.GetEffectiveProcessingTimeout(typeof(PriorityEvent)))
                .IsEqualTo(TimeSpan.FromSeconds(60));
            _ = await Assert.That(globalOptions.GetEffectiveEnableBatchSending(typeof(PriorityEvent))).IsTrue();
            // Non-overridden event type uses global defaults
            _ = await Assert.That(globalOptions.GetEffectiveMaxRetryCount(typeof(OtherEvent))).IsEqualTo(5);
            _ = await Assert
                .That(globalOptions.GetEffectiveProcessingTimeout(typeof(OtherEvent)))
                .IsEqualTo(TimeSpan.FromSeconds(60));
            _ = await Assert.That(globalOptions.GetEffectiveEnableBatchSending(typeof(OtherEvent))).IsFalse();
        }
    }

    [Test]
    public async Task OutboxEventTypeOptions_WithNullOverrideProperties_FallsBackToGlobalDefaults()
    {
        var globalOptions = new OutboxProcessorOptions
        {
            MaxRetryCount = 7,
            ProcessingTimeout = TimeSpan.FromSeconds(45),
            EnableBatchSending = true,
            EventTypeOverrides =
            {
                // Override entry exists but all properties are null -> all fall back to global
                [typeof(NullOverrideEvent)] = new OutboxEventTypeOptions(),
            },
        };

        using (Assert.Multiple())
        {
            _ = await Assert.That(globalOptions.GetEffectiveMaxRetryCount(typeof(NullOverrideEvent))).IsEqualTo(7);
            _ = await Assert
                .That(globalOptions.GetEffectiveProcessingTimeout(typeof(NullOverrideEvent)))
                .IsEqualTo(TimeSpan.FromSeconds(45));
            _ = await Assert.That(globalOptions.GetEffectiveEnableBatchSending(typeof(NullOverrideEvent))).IsTrue();
        }
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task ExecuteAsync_WithPendingMessages_RecordsProcessedMetric(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        var processedTotal = 0L;
        meterListener.SetMeasurementEventCallback<long>(
            (instrument, measurement, _, _) =>
            {
                if (string.Equals(instrument.Name, "pulse.outbox.processed.total", StringComparison.Ordinal))
                {
                    _ = Interlocked.Add(ref processedTotal, measurement);
                }
            }
        );
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        meterListener.RecordObservableInstruments();

        _ = await Assert.That(Volatile.Read(ref processedTotal)).IsGreaterThanOrEqualTo(1L);
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task ExecuteAsync_WithTransportFailure_RecordsFailedMetric(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        var failedTotal = 0L;
        meterListener.SetMeasurementEventCallback<long>(
            (instrument, measurement, _, _) =>
            {
                if (string.Equals(instrument.Name, "pulse.outbox.failed.total", StringComparison.Ordinal))
                {
                    _ = Interlocked.Add(ref failedTotal, measurement);
                }
            }
        );
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 3 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(Volatile.Read(ref failedTotal)).IsGreaterThanOrEqualTo(1L);
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task ExecuteAsync_WithExceededRetries_RecordsDeadLetterMetric(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        var deadLetterTotal = 0L;
        meterListener.SetMeasurementEventCallback<long>(
            (instrument, measurement, _, _) =>
            {
                if (string.Equals(instrument.Name, "pulse.outbox.deadletter.total", StringComparison.Ordinal))
                {
                    _ = Interlocked.Add(ref deadLetterTotal, measurement);
                }
            }
        );
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50), MaxRetryCount = 2 }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        message.RetryCount = 1;
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(Volatile.Read(ref deadLetterTotal)).IsGreaterThanOrEqualTo(1L);
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task ExecuteAsync_AfterProcessingCycle_RecordsProcessingDuration(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        var durationRecorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        meterListener.SetMeasurementEventCallback<double>(
            (instrument, _, _, _) =>
            {
                if (string.Equals(instrument.Name, "pulse.outbox.processing.duration", StringComparison.Ordinal))
                {
                    _ = durationRecorded.TrySetResult();
                }
            }
        );
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await service.StartAsync(cts.Token).ConfigureAwait(false);

        // Wait for the measurement itself. A poll signal is not enough: the pending-count refresh signals a
        // poll before ProcessBatchAsync finishes, so cancelling right after it can skip the Record call.
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await durationRecorded.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);

        await cts.CancelAsync().ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(durationRecorded.Task.IsCompletedSuccessfully).IsTrue();
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task ExecuteAsync_WithSemanticConventionUnits_RecordsSecondsAndMessageUnits(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var collector = new PulseMeasurementCollector();

        using var repository = new InMemoryOutboxRepository();
        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            CreateLogger(),
            TimeProvider.System,
            Options.Create(new ActivityAndMetricsOptions { UseSemanticConventionUnits = true })
        );

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await service.StartAsync(cts.Token).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);

        // The duration is recorded after ProcessBatchAsync returns; the pending-count refresh also signals a
        // poll, so wait for further polls until the measurement arrived instead of counting signals.
        while (!collector.For("pulse.outbox.processing.duration").Any(m => m.Unit == "s"))
        {
            await repository.WaitForPollAsync(1, timeoutCts.Token).ConfigureAwait(false);
        }

        await cts.CancelAsync().ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(collector.For("pulse.outbox.processing.duration").Any(m => m.Unit == "s")).IsTrue();
            _ = await Assert
                .That(collector.For("pulse.outbox.processed.total").Any(m => m.Unit == "{message}"))
                .IsTrue();
        }
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task ExecuteAsync_WithPendingMessages_ObservableGaugeReflectsPendingCount(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };

        var pendingObserved = -1L;
        meterListener.SetMeasurementEventCallback<long>(
            (instrument, measurement, _, _) =>
            {
                if (string.Equals(instrument.Name, "pulse.outbox.pending", StringComparison.Ordinal))
                {
                    Volatile.Write(ref pendingObserved, measurement);
                }
            }
        );
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        // Add 3 pending messages before starting
        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);

        // Wait deterministically for the processor to mark all 3 messages.
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(3, timeoutCts.Token).ConfigureAwait(false);

        // After all messages are marked, ProcessBatchAsync performs a post-batch
        // RefreshPendingCountAsync that brings the gauge to 0. We poll for that convergence
        // before stopping the service — a TaskCompletionSource gate is impractical because
        // gauge observation is pull-based (RecordObservableInstruments). The deadline is
        // generous so we tolerate CI thread-pool saturation; cancellation here is benign and
        // we proceed to the final assertion either way.
        var convergenceDeadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTimeOffset.UtcNow < convergenceDeadline && !cancellationToken.IsCancellationRequested)
        {
            meterListener.RecordObservableInstruments();
            if (Volatile.Read(ref pendingObserved) == 0L)
            {
                break;
            }

            try
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        meterListener.RecordObservableInstruments();
        var lateObservation = Volatile.Read(ref pendingObserved);

        // After all messages are processed, the pending gauge must converge to 0.
        _ = await Assert.That(lateObservation).IsEqualTo(0L);
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task Dispose_ReleasesPendingGaugeInstrument()
    {
        var gaugeCompleted = false;
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (
                string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal)
                && string.Equals(instrument.Name, "pulse.outbox.pending", StringComparison.Ordinal)
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.MeasurementsCompleted = (instrument, _) =>
        {
            if (string.Equals(instrument.Name, "pulse.outbox.pending", StringComparison.Ordinal))
            {
                Volatile.Write(ref gaugeCompleted, value: true);
            }
        };
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions());
        var logger = CreateLogger();
        var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        service.Dispose();

        // Disposing the service must release its observable gauge so the instance is not
        // rooted for the process lifetime by a static Meter.
        _ = await Assert.That(Volatile.Read(ref gaugeCompleted)).IsTrue();
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    public async Task Dispose_ReleasesCounterAndHistogramInstruments()
    {
        string[] names =
        [
            "pulse.outbox.processed.total",
            "pulse.outbox.failed.total",
            "pulse.outbox.deadletter.total",
            "pulse.outbox.processing.duration",
        ];
        var published = new ConcurrentBag<Instrument>();
        var completed = new ConcurrentBag<Instrument>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (
                string.Equals(instrument.Meter.Name, "NetEvolve.Pulse", StringComparison.Ordinal)
                && names.Contains(instrument.Name, StringComparer.Ordinal)
            )
            {
                published.Add(instrument);
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.MeasurementsCompleted = (instrument, _) => completed.Add(instrument);
        meterListener.Start();
        var publishedBefore = published.ToArray();

        using var repository = new InMemoryOutboxRepository();
        var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            new InMemoryMessageTransport(),
            CreateLifetime(),
            Options.Create(new OutboxProcessorOptions()),
            CreateLogger(),
            TimeProvider.System
        );
        var created = published.Except(publishedBefore).ToArray();

        service.Dispose();

        // Other tests may create services in parallel, so look for one meter whose four instruments were released.
        var released = created
            .GroupBy(i => i.Meter)
            .Any(g => g.Select(i => i.Name).Distinct().Count() == names.Length && g.All(completed.Contains));

        _ = await Assert.That(released).IsTrue();
    }

    [Test]
    public async Task ExecuteAsync_WithExponentialBackoffEnabled_SetsNextRetryAt(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new FailingMessageTransport(failCount: int.MaxValue);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                MaxRetryCount = 3,
                EnableExponentialBackoff = true,
                BaseRetryDelay = TimeSpan.FromSeconds(1),
                AddJitter = false,
            }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        var startTime = DateTimeOffset.UtcNow;

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Get the failed message from the repository
        var failedMessage = repository._messages.Find(m => m.Status == OutboxMessageStatus.Failed);

        _ = await Assert.That(failedMessage).IsNotNull();
        _ = await Assert.That(failedMessage!.NextRetryAt).IsNotNull();
        // NextRetryAt should be ~1 second after processing. Processing happens quickly after StartAsync,
        // so NextRetryAt ≈ startTime + 1000ms. Asserting > startTime + 500ms is always satisfied
        // regardless of how long StopAsync or OS scheduling takes, making this assertion time-stable.
        _ = await Assert.That(failedMessage.NextRetryAt!.Value).IsGreaterThan(startTime.AddMilliseconds(500));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ExecuteAsync_WithExponentialBackoffDisabled_SetsNextRetryAtOnePollingIntervalAhead(
        bool enableBatchSending,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeProvider = new TimerSignalingTimeProvider();
        using var repository = new InMemoryOutboxRepository(timeProvider);
        var transport = new TimedFailingMessageTransport(timeProvider);
        var pollingInterval = TimeSpan.FromSeconds(5);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = pollingInterval,
                MaxRetryCount = 3,
                EnableBatchSending = enableBatchSending,
            }
        );
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            CreateLogger(),
            timeProvider
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);
        var failedAt = timeProvider.GetUtcNow();

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(message.Status).IsEqualTo(OutboxMessageStatus.Failed);
            _ = await Assert.That(message.NextRetryAt).IsEqualTo(failedAt + pollingInterval);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ExecuteAsync_WithExponentialBackoffEnabled_SetsNextRetryAtFromInjectedTimeProvider(
        bool enableBatchSending,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeProvider = new TimerSignalingTimeProvider();
        using var repository = new InMemoryOutboxRepository(timeProvider);
        var transport = new TimedFailingMessageTransport(timeProvider);
        var baseRetryDelay = TimeSpan.FromSeconds(10);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromSeconds(5),
                MaxRetryCount = 3,
                EnableBatchSending = enableBatchSending,
                EnableExponentialBackoff = true,
                BaseRetryDelay = baseRetryDelay,
                AddJitter = false,
            }
        );
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            CreateLogger(),
            timeProvider
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);
        var failedAt = timeProvider.GetUtcNow();

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(message.Status).IsEqualTo(OutboxMessageStatus.Failed);
            _ = await Assert.That(message.NextRetryAt).IsEqualTo(failedAt + baseRetryDelay);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ExecuteAsync_WithExponentialBackoffDisabled_RetriesOncePerPollingInterval(
        bool enableBatchSending,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeProvider = new TimerSignalingTimeProvider();
        using var repository = new InMemoryOutboxRepository(timeProvider);
        var transport = new TimedFailingMessageTransport(timeProvider);
        var pollingInterval = TimeSpan.FromSeconds(5);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = pollingInterval,
                MaxRetryCount = 3,
                EnableBatchSending = enableBatchSending,
            }
        );
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            CreateLogger(),
            timeProvider
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await timeProvider.WaitForTimerAsync(timeoutCts.Token).ConfigureAwait(false);
        var attemptsWithinFirstInterval = transport.Attempts.Count;
        var statusWithinFirstInterval = message.Status;

        timeProvider.Advance(pollingInterval);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await timeProvider.WaitForTimerAsync(timeoutCts.Token).ConfigureAwait(false);

        timeProvider.Advance(pollingInterval);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        var attempts = transport.Attempts.ToArray();
        using (Assert.Multiple())
        {
            _ = await Assert.That(attemptsWithinFirstInterval).IsEqualTo(1);
            _ = await Assert.That(statusWithinFirstInterval).IsEqualTo(OutboxMessageStatus.Failed);
            _ = await Assert.That(attempts.Length).IsEqualTo(3);
            _ = await Assert.That(attempts[1] - attempts[0]).IsGreaterThanOrEqualTo(pollingInterval);
            _ = await Assert.That(attempts[2] - attempts[1]).IsGreaterThanOrEqualTo(pollingInterval);
            _ = await Assert.That(repository.DeadLetterMessageIds).IsEquivalentTo([message.Id]);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ExecuteAsync_WhenEveryFetchedMessageFails_WaitsForPollingIntervalBeforeNextCycle(
        bool enableBatchSending,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeProvider = new TimerSignalingTimeProvider();
        using var repository = new InMemoryOutboxRepository(timeProvider) { IgnoreNextRetryAt = true };
        var transport = new TimedFailingMessageTransport(timeProvider);
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromSeconds(5),
                MaxRetryCount = 3,
                EnableBatchSending = enableBatchSending,
            }
        );
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            CreateLogger(),
            timeProvider
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await timeProvider.WaitForTimerAsync(timeoutCts.Token).ConfigureAwait(false);
        var attemptsBeforeDelay = transport.Attempts.Count;
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(attemptsBeforeDelay).IsEqualTo(1);
            _ = await Assert.That(repository.DeadLetterMessageIds).IsEmpty();
        }
    }

    [Test]
    public async Task GetPendingAsync_WithFutureNextRetryAt_ExcludesMessage(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var futureTime = DateTimeOffset.UtcNow.AddSeconds(10);

        var message = CreateMessage();
        message.NextRetryAt = futureTime;
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        var pending = await repository.GetPendingAsync(batchSize: 10, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(pending.Count).IsEqualTo(0);
    }

    [Test]
    public async Task GetPendingAsync_WithPastNextRetryAt_IncludesMessage(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var pastTime = DateTimeOffset.UtcNow.AddSeconds(-10);

        var message = CreateMessage();
        message.NextRetryAt = pastTime;
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        var pending = await repository.GetPendingAsync(batchSize: 10, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(pending.Count).IsEqualTo(1);
    }

    [Test]
    public async Task GetFailedForRetryAsync_WithFutureNextRetryAt_ExcludesMessage(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var futureTime = DateTimeOffset.UtcNow.AddSeconds(10);

        var message = CreateMessage();
        message.Status = OutboxMessageStatus.Failed;
        message.RetryCount = 1;
        message.NextRetryAt = futureTime;
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        var failedForRetry = await repository
            .GetFailedForRetryAsync(maxRetryCount: 3, batchSize: 10, cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(failedForRetry.Count).IsEqualTo(0);
    }

    [Test]
    public async Task GetFailedForRetryAsync_WithPastNextRetryAt_IncludesMessage(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var pastTime = DateTimeOffset.UtcNow.AddSeconds(-10);

        var message = CreateMessage();
        message.Status = OutboxMessageStatus.Failed;
        message.RetryCount = 1;
        message.NextRetryAt = pastTime;
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        var failedForRetry = await repository
            .GetFailedForRetryAsync(maxRetryCount: 3, batchSize: 10, cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(failedForRetry.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ExecuteAsync_WaitsForApplicationStarted_BeforeProcessingMessages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var lifetime = new PendingStartLifetime();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            lifetime,
            options,
            logger,
            TimeProvider.System
        );

        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);

        // Give the service ample time to run polling cycles if it were already started.
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.SentMessages).IsEmpty();
            _ = await Assert.That(repository.GetPendingCallCount).IsEqualTo(0);
        }

        // Now signal that the application has fully started.
        lifetime.SignalStarted();

        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        // Processing must have happened after ApplicationStarted fired.
        _ = await Assert.That(transport.SentMessages).HasSingleItem();
    }

    [Test]
    public async Task StopAsync_BeforeApplicationStarted_CompletesWithoutWaitingForStartup(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var lifetime = new PendingStartLifetime();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            lifetime,
            options,
            logger,
            TimeProvider.System
        );

        // Startup never completes: ApplicationStarted is never signaled.
        await service.StartAsync(cancellationToken).ConfigureAwait(false);

        // Stopping must not hang until the caller-provided token expires; ExecuteAsync has to
        // observe the stopping token while still waiting for ApplicationStarted.
        using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stopTimeout.CancelAfter(TimeSpan.FromSeconds(5));
        await service.StopAsync(stopTimeout.Token).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(service.ExecuteTask).IsNotNull();
            _ = await Assert.That(service.ExecuteTask.IsCompleted).IsTrue();
            _ = await Assert.That(repository.GetPendingCallCount).IsEqualTo(0);
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenDatabaseIsUnhealthy_SkipsProcessingCycle(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository { IsHealthy = false };
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = Mock.Logger<OutboxProcessorHostedService>();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForHealthChecksAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        var unhealthyLogs = logger
            .Entries.Where(e =>
                e.LogLevel == LogLevel.Error && e.Message.Contains("Database is unhealthy", StringComparison.Ordinal)
            )
            .ToList();

        using (Assert.Multiple())
        {
            _ = await Assert.That(repository.IsHealthyCallCount).IsGreaterThanOrEqualTo(2);
            _ = await Assert.That(repository.GetPendingCallCount).IsEqualTo(0);
            _ = await Assert.That(transport.SentMessages).IsEmpty();
            _ = await Assert.That(repository.CompletedMessageIds).IsEmpty();
            _ = await Assert.That(unhealthyLogs.Count).IsGreaterThanOrEqualTo(1);
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenTransportIsUnhealthy_SkipsProcessingCycle(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        using var healthCheckEvent = new SemaphoreSlim(0, int.MaxValue);
        var isHealthyCallCount = 0;
        var transport = Mock.Of<IMessageTransport>();
        _ = transport
            .IsHealthyAsync(Arg.Any<CancellationToken>())
            .Returns(false)
            .Callback(() =>
            {
                _ = Interlocked.Increment(ref isHealthyCallCount);
                _ = healthCheckEvent.Release();
            });
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = Mock.Logger<OutboxProcessorHostedService>();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport.Object,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await WaitForSignalsAsync(healthCheckEvent, 2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        var unhealthyLogs = logger
            .Entries.Where(e =>
                e.LogLevel == LogLevel.Warning
                && e.Message.Contains("Message transport is unhealthy", StringComparison.Ordinal)
            )
            .ToList();

        using (Assert.Multiple())
        {
            _ = await Assert.That(Volatile.Read(ref isHealthyCallCount)).IsGreaterThanOrEqualTo(2);
            _ = await Assert.That(repository.GetPendingCallCount).IsEqualTo(0);
            _ = await Assert.That(unhealthyLogs.Count).IsGreaterThanOrEqualTo(1);
            var storedMessage = repository._messages.Find(m => m.Id == message.Id);
            _ = await Assert.That(storedMessage).IsNotNull();
            _ = await Assert.That(storedMessage!.Status).IsEqualTo(OutboxMessageStatus.Pending);
        }

        transport.SendAsync(Arg.Any<OutboxMessage>(), Arg.Any<CancellationToken>()).WasCalled(Times.Never);
        transport
            .SendBatchAsync(Arg.Any<IEnumerable<OutboxMessage>>(), Arg.Any<CancellationToken>())
            .WasCalled(Times.Never);
    }

    [Test]
    public async Task ExecuteAsync_WhenDisableProcessingIsTrue_NeverPolls(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(
            new OutboxProcessorOptions { DisableProcessing = true, PollingInterval = TimeSpan.FromMilliseconds(50) }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await service.StartAsync(cts.Token).ConfigureAwait(false);
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(repository.GetPendingCallCount).IsEqualTo(0);
            _ = await Assert.That(transport.SentMessages).IsEmpty();
        }
    }

    [Test]
    public async Task RefreshPendingCountAsync_WhenRepositoryThrows_LogsWarningAndContinuesPolling(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository { ThrowOnGetPendingCount = true };
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = Mock.Logger<OutboxProcessorHostedService>();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForPendingCountsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        var metricWarnings = logger
            .Entries.Where(e =>
                e.LogLevel == LogLevel.Warning
                && e.Message.Contains("Failed to record outbox metric", StringComparison.Ordinal)
                && e.Exception is InvalidOperationException
            )
            .ToList();

        using (Assert.Multiple())
        {
            _ = await Assert.That(repository.GetPendingCountCallCount).IsGreaterThanOrEqualTo(2);
            _ = await Assert.That(metricWarnings.Count).IsGreaterThanOrEqualTo(1);
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenStoppedDuringErrorBackoff_CompletesAndLogsProcessorStopped(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository { ThrowOnIsHealthy = true };
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMinutes(5) });
        var logger = Mock.Logger<OutboxProcessorHostedService>();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForHealthChecksAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        var stoppedLogs = logger
            .Entries.Where(e =>
                e.LogLevel == LogLevel.Information
                && e.Message.Contains("Outbox processor stopped", StringComparison.Ordinal)
            )
            .ToList();

        using (Assert.Multiple())
        {
            _ = await Assert.That(service.ExecuteTask).IsNotNull();
            _ = await Assert.That(service.ExecuteTask.IsCompletedSuccessfully).IsTrue();
            _ = await Assert.That(stoppedLogs).HasSingleItem();
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenCycleThrows_RetriesAfterBackoffAndResumesProcessing(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository { ThrowOnIsHealthy = true };
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = Mock.Logger<OutboxProcessorHostedService>();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForHealthChecksAsync(2, timeoutCts.Token).ConfigureAwait(false);

        repository.ThrowOnIsHealthy = false;

        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        var errorLogs = logger.Entries.Where(e => e.LogLevel == LogLevel.Error && e.Exception is not null).ToList();

        using (Assert.Multiple())
        {
            _ = await Assert.That(errorLogs.Count).IsGreaterThanOrEqualTo(2);
            _ = await Assert.That(transport.SentMessages).HasSingleItem();
            _ = await Assert.That(service.ExecuteTask!.IsCompletedSuccessfully).IsTrue();
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenGetPendingCountThrows_StillProcessesPendingMessages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository { ThrowOnGetPendingCount = true };
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(transport.SentMessages).HasSingleItem();
            _ = await Assert.That(repository.CompletedMessageIds).Contains(message.Id);
        }
    }

    [Test]
    public async Task ExecuteAsync_WithDefaultGetPendingCount_StillProcessesPendingMessages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new DefaultCountOutboxRepository();
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message = CreateMessage();
        await repository.AddAsync(message, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForCompletionAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(transport.SentMessages).HasSingleItem();
    }

    [Test]
    public async Task ExecuteAsync_WithBatchSendFailureAndExponentialBackoffEnabled_SetsNextRetryAtOnFailedMessages(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var transport = new BatchFailingMessageTransport();
        var options = Options.Create(
            new OutboxProcessorOptions
            {
                PollingInterval = TimeSpan.FromMilliseconds(50),
                EnableBatchSending = true,
                EnableExponentialBackoff = true,
                BaseRetryDelay = TimeSpan.FromSeconds(1),
                AddJitter = false,
                MaxRetryCount = 5,
            }
        );
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        var message1 = CreateMessage();
        var message2 = CreateMessage();
        await repository.AddAsync(message1, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(message2, cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        using (Assert.Multiple())
        {
            var msg1 = repository._messages.Find(m => m.Id == message1.Id);
            var msg2 = repository._messages.Find(m => m.Id == message2.Id);

            _ = await Assert.That(msg1).IsNotNull();
            _ = await Assert.That(msg1!.Status).IsEqualTo(OutboxMessageStatus.Failed);
            _ = await Assert.That(msg1.NextRetryAt).IsNotNull();

            _ = await Assert.That(msg2).IsNotNull();
            _ = await Assert.That(msg2!.Status).IsEqualTo(OutboxMessageStatus.Failed);
            _ = await Assert.That(msg2.NextRetryAt).IsNotNull();
        }
    }

    [Test]
    public async Task ExecuteAsync_WhenDatabaseBecomesHealthy_ResumesProcessing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository { IsHealthy = false };
        var transport = new InMemoryMessageTransport();
        var options = Options.Create(new OutboxProcessorOptions { PollingInterval = TimeSpan.FromMilliseconds(50) });
        var logger = CreateLogger();
        using var service = new OutboxProcessorHostedService(
            CreateScopeFactory(repository),
            transport,
            CreateLifetime(),
            options,
            logger,
            TimeProvider.System
        );

        await repository.AddAsync(CreateMessage(), cancellationToken).ConfigureAwait(false);

        await service.StartAsync(cancellationToken).ConfigureAwait(false);

        // Allow several unhealthy cycles to pass.
        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await repository.WaitForHealthChecksAsync(2, timeoutCts.Token).ConfigureAwait(false);

        _ = await Assert.That(transport.SentMessages).IsEmpty();

        // Restore database health and allow processing to resume.
        repository.IsHealthy = true;

        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(transport.SentMessages).HasSingleItem();
    }

    private static ILogger<OutboxProcessorHostedService> CreateLogger() =>
        new ServiceCollection()
            .AddLogging()
            .BuildServiceProvider()
            .GetRequiredService<ILogger<OutboxProcessorHostedService>>();

    private static FakeHostApplicationLifetime CreateLifetime() => new();

    /// <summary>
    /// Creates the upper bound for waiting on a processor signal (marking or poll), linked to the test token.
    /// </summary>
    /// <remarks>
    /// The waits are event driven and return as soon as the signal arrives, so this bound only matters when
    /// the processor really hangs. It must not be tight: the bound also covers the thread-pool dispatch of the
    /// processor's first <c>Parallel.ForEachAsync</c> work item, and the <c>OutboxMetrics</c> tests are scheduled
    /// right at test-host start-up, where CI runners (several test hosts plus containers on a few cores) have
    /// been observed to delay that dispatch beyond the previous 5 second bound.
    /// </remarks>
    private static CancellationTokenSource CreateSignalTimeout(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        return cts;
    }

    private static async Task WaitForSignalsAsync(SemaphoreSlim signal, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        for (var i = 0; i < count; i++)
        {
            await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Builds an <see cref="IServiceScopeFactory"/> whose scopes always resolve the given
    /// <paramref name="repository"/> instance, mirroring how the hosted service resolves
    /// <see cref="IOutboxRepository"/> from a fresh scope per polling cycle in production while
    /// letting tests keep asserting against a single repository instance.
    /// </summary>
    private static IServiceScopeFactory CreateScopeFactory(IOutboxRepository repository) =>
        new ServiceCollection()
            .AddSingleton(repository)
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

    private static OutboxMessage CreateMessage(Type? eventType = null) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = eventType ?? typeof(TestOutboxEvent),
            Payload = """{"data":"test"}""",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            Status = OutboxMessageStatus.Pending,
        };

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ExecuteAsync_WithUndecryptablePayload_FailsOnlyThatMessage(
        bool batchSending,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var valid = CreateEncryptedMessage("enc:v1:valid");
        var broken = CreateEncryptedMessage("enc:v1:broken");
        await repository.AddAsync(valid, cancellationToken).ConfigureAwait(false);
        await repository.AddAsync(broken, cancellationToken).ConfigureAwait(false);

        using var service = CreateEncryptedService(repository, batchSending);

        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        await repository.WaitForMarkingsAsync(2, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.CompletedMessageIds).IsEquivalentTo([valid.Id]);
        _ = await Assert.That(repository.FailedMessageIds).IsEquivalentTo([broken.Id]);
    }

    [Test]
    public async Task ExecuteAsync_WithOnlyUndecryptableBatch_CompletesNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        var broken = CreateEncryptedMessage("enc:v1:broken");
        await repository.AddAsync(broken, cancellationToken).ConfigureAwait(false);

        using var service = CreateEncryptedService(repository, batchSending: true);

        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.FailedMessageIds).IsEquivalentTo([broken.Id]);
        _ = await Assert.That(repository.CompletedMessageIds).IsEmpty();
    }

    [Test]
    [NotInParallel("OutboxMetrics")]
    [Arguments(1)]
    [Arguments(2)]
    public async Task ExecuteAsync_WhenFailureMetricThrows_StillRecordsTheFailure(
        int maxRetryCount,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (
                string.Equals(instrument.Name, "pulse.outbox.failed.total", StringComparison.Ordinal)
                || string.Equals(instrument.Name, "pulse.outbox.deadletter.total", StringComparison.Ordinal)
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, _, _) => throw new InvalidOperationException("metric"));
        meterListener.Start();

        using var repository = new InMemoryOutboxRepository();
        var broken = CreateEncryptedMessage("enc:v1:broken");
        await repository.AddAsync(broken, cancellationToken).ConfigureAwait(false);

        using var service = CreateEncryptedService(repository, batchSending: false, maxRetryCount);

        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        await repository.WaitForMarkingsAsync(1, timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.FailedMessageIds.Count + repository.DeadLetterMessageIds.Count).IsEqualTo(1);
    }

    [Test]
    public async Task StopAsync_WhileDecryptingABatch_MarksNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var repository = new InMemoryOutboxRepository();
        await repository.AddAsync(CreateEncryptedMessage("enc:v1:slow"), cancellationToken).ConfigureAwait(false);
        var encryptor = new FailingOnBrokenEncryptor();

        using var service = CreateEncryptedService(repository, batchSending: true, encryptor: encryptor);

        using var timeoutCts = CreateSignalTimeout(cancellationToken);
        await service.StartAsync(cancellationToken).ConfigureAwait(false);
        await encryptor.Decrypting.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        await service.StopAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(repository.FailedMessageIds).IsEmpty();
        _ = await Assert.That(repository.CompletedMessageIds).IsEmpty();
    }

    private static OutboxProcessorHostedService CreateEncryptedService(
        InMemoryOutboxRepository repository,
        bool batchSending,
        int? maxRetryCount = null,
        FailingOnBrokenEncryptor? encryptor = null
    ) =>
        new(
            CreateScopeFactory(repository),
            new InMemoryMessageTransport(),
            CreateLifetime(),
            Options.Create(
                new OutboxProcessorOptions
                {
                    EnableBatchSending = batchSending,
                    PollingInterval = TimeSpan.FromMinutes(1),
                    MaxRetryCount = maxRetryCount ?? new OutboxProcessorOptions().MaxRetryCount,
                }
            ),
            CreateLogger(),
            TimeProvider.System,
            encryptor: encryptor ?? new FailingOnBrokenEncryptor()
        );

    private static OutboxMessage CreateEncryptedMessage(string payload) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = typeof(OutboxProcessorHostedServiceTests),
            Payload = payload,
            Status = OutboxMessageStatus.Pending,
        };

    private sealed class FailingOnBrokenEncryptor : IOutboxMessageEncryptor
    {
        public ValueTask<string> EncryptAsync(string plaintext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(plaintext);

        public TaskCompletionSource Decrypting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<string> DecryptAsync(string ciphertext, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (ciphertext == "slow")
            {
                _ = Decrypting.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            return ciphertext == "broken" ? throw new InvalidOperationException("broken") : ciphertext;
        }
    }

    private sealed class InMemoryOutboxRepository(TimeProvider? timeProvider = null) : IOutboxRepository, IDisposable
    {
        private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
        internal readonly List<OutboxMessage> _messages = [];
        private readonly object _lock = new();
        private readonly SemaphoreSlim _markingEvent = new(0, int.MaxValue);
        private readonly SemaphoreSlim _pollEvent = new(0, int.MaxValue);
        private readonly SemaphoreSlim _healthCheckEvent = new(0, int.MaxValue);
        private readonly SemaphoreSlim _pendingCountEvent = new(0, int.MaxValue);
        private int _isHealthyCallCount;
        private int _getPendingCountCallCount;
        private readonly SemaphoreSlim _failedFetchEvent = new(0, int.MaxValue);

        /// <summary>
        /// Waits until at least <paramref name="count"/> processing events (completed, failed, or dead-letter)
        /// have been recorded, or the <paramref name="cancellationToken"/> is cancelled.
        /// </summary>
        public async Task WaitForMarkingsAsync(int count, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (var i = 0; i < count; i++)
            {
                try
                {
                    await _markingEvent.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex)
                {
                    int polls;
                    string statuses;
                    lock (_lock)
                    {
                        polls = GetPendingCallCount;
                        statuses = string.Join(", ", _messages.Select(m => $"{m.Status}(retry {m.RetryCount})"));
                    }

                    // Distinguishes "never polled" from "polled but stuck in Processing" on a CI failure. Stays an
                    // OperationCanceledException because the cause may be the wait bound or the test token itself.
                    throw new OperationCanceledException(
                        $"Wait cancelled after {i} of {count} markings; polls: {polls}; messages: [{statuses}].",
                        ex,
                        ex.CancellationToken
                    );
                }
            }
        }

        /// <summary>
        /// Waits until <see cref="GetFailedForRetryAsync"/> has been called at least once, or the
        /// <paramref name="cancellationToken"/> is cancelled.
        /// </summary>
        public Task WaitForFailedFetchAsync(CancellationToken cancellationToken = default) =>
            _failedFetchEvent.WaitAsync(cancellationToken);

        /// <summary>
        /// Waits until at least <paramref name="count"/> polling calls (<see cref="GetPendingAsync"/> or
        /// <see cref="GetPendingCountAsync"/>) have occurred, or the <paramref name="cancellationToken"/> is
        /// cancelled. Avoids relying on fixed <c>Task.Delay</c> margins that are flaky under CI load.
        /// </summary>
        public Task WaitForPollAsync(int count, CancellationToken cancellationToken = default) =>
            WaitForSignalsAsync(_pollEvent, count, cancellationToken);

        public List<Guid> CompletedMessageIds { get; } = [];
        public List<Guid> FailedMessageIds { get; } = [];
        public List<Guid> DeadLetterMessageIds { get; } = [];
        public int GetPendingCallCount { get; private set; }
        public int LastBatchSizeRequested { get; private set; }
        public int? LastMaxRetryCountRequested { get; private set; }
        public bool ThrowOnGetPendingCount { get; set; }

        /// <summary>
        /// Drops the retry time passed to <see cref="MarkAsFailedAsync(Guid, string, DateTimeOffset?, CancellationToken)"/>,
        /// like a third-party repository that only implements the overload without a retry time.
        /// </summary>
        public bool IgnoreNextRetryAt { get; set; }

        public Task AddAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                _messages.Add(message);
            }

            return Task.CompletedTask;
        }

        public Task<int> DeleteCompletedAsync(TimeSpan olderThan, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public bool IsHealthy { get; set; } = true;

        public bool ThrowOnIsHealthy { get; set; }

        public int IsHealthyCallCount => Volatile.Read(ref _isHealthyCallCount);

        public int GetPendingCountCallCount => Volatile.Read(ref _getPendingCountCallCount);

        /// <summary>
        /// Waits until <see cref="IsHealthyAsync"/> has been called at least <paramref name="count"/> times,
        /// i.e. the processor has reached the database health gate of that many cycles.
        /// </summary>
        public Task WaitForHealthChecksAsync(int count, CancellationToken cancellationToken = default) =>
            WaitForSignalsAsync(_healthCheckEvent, count, cancellationToken);

        /// <summary>
        /// Waits until <see cref="GetPendingCountAsync"/> has been called at least <paramref name="count"/> times,
        /// including calls that throw because <see cref="ThrowOnGetPendingCount"/> is set.
        /// </summary>
        public Task WaitForPendingCountsAsync(int count, CancellationToken cancellationToken = default) =>
            WaitForSignalsAsync(_pendingCountEvent, count, cancellationToken);

        [SuppressMessage(
            "Usage",
            "NE0009:Method or local function has a CancellationToken parameter but does not check for cancellation at the start of its body",
            Justification = "This fake must count and signal every health check before honoring cancellation, so tests waiting on WaitForHealthChecksAsync observe calls made with an already-cancelled stopping token instead of hanging."
        )]
        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
        {
            _ = Interlocked.Increment(ref _isHealthyCallCount);
            _ = _healthCheckEvent.Release();

            cancellationToken.ThrowIfCancellationRequested();

            if (ThrowOnIsHealthy)
            {
                throw new InvalidOperationException("simulated");
            }

            return Task.FromResult(IsHealthy);
        }

        [SuppressMessage(
            "Usage",
            "NE0009:Method or local function has a CancellationToken parameter but does not check for cancellation at the start of its body",
            Justification = "This fake must count and signal every pending-count call, including cancelled and throwing ones, before honoring cancellation, so tests waiting on WaitForPendingCountsAsync observe the call instead of hanging."
        )]
        public Task<long> GetPendingCountAsync(CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                GetPendingCallCount++;
                _ = Interlocked.Increment(ref _getPendingCountCallCount);
                _ = _pollEvent.Release();
                _ = _pendingCountEvent.Release();

                cancellationToken.ThrowIfCancellationRequested();

                if (ThrowOnGetPendingCount)
                {
                    throw new InvalidOperationException("simulated");
                }

                var count = _messages.Count(m => m.Status == OutboxMessageStatus.Pending);
                return Task.FromResult((long)count);
            }
        }

        public Task<IReadOnlyList<OutboxMessage>> GetFailedForRetryAsync(
            int maxRetryCount,
            int batchSize,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            var now = _timeProvider.GetUtcNow();
            lock (_lock)
            {
                LastMaxRetryCountRequested = maxRetryCount;
                _ = _failedFetchEvent.Release();

                var messages = _messages
                    .Where(m =>
                        m.Status == OutboxMessageStatus.Failed
                        && m.RetryCount < maxRetryCount
                        && (m.NextRetryAt == null || m.NextRetryAt <= now)
                    )
                    .Take(batchSize)
                    .ToList();

                foreach (var msg in messages)
                {
                    msg.Status = OutboxMessageStatus.Processing;
                }

                return Task.FromResult<IReadOnlyList<OutboxMessage>>(messages);
            }
        }

        public Task<IReadOnlyList<OutboxMessage>> GetPendingAsync(
            int batchSize,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            var now = _timeProvider.GetUtcNow();
            lock (_lock)
            {
                GetPendingCallCount++;
                LastBatchSizeRequested = batchSize;

                var messages = _messages
                    .Where(m =>
                        m.Status == OutboxMessageStatus.Pending && (m.NextRetryAt == null || m.NextRetryAt <= now)
                    )
                    .Take(batchSize)
                    .ToList();

                foreach (var msg in messages)
                {
                    msg.Status = OutboxMessageStatus.Processing;
                }

                _ = _pollEvent.Release();

                return Task.FromResult<IReadOnlyList<OutboxMessage>>(messages);
            }
        }

        public Task MarkAsCompletedAsync(Guid messageId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                CompletedMessageIds.Add(messageId);
                var message = _messages.Find(m => m.Id == messageId);
                if (message is not null)
                {
                    message.Status = OutboxMessageStatus.Completed;
                    message.ProcessedAt = DateTimeOffset.UtcNow;
                }
            }

            _ = _markingEvent.Release();
            return Task.CompletedTask;
        }

        public Task MarkAsDeadLetterAsync(
            Guid messageId,
            string errorMessage,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                DeadLetterMessageIds.Add(messageId);
                var message = _messages.Find(m => m.Id == messageId);
                if (message is not null)
                {
                    message.Status = OutboxMessageStatus.DeadLetter;
                    message.Error = errorMessage;
                }
            }

            _ = _markingEvent.Release();
            return Task.CompletedTask;
        }

        public Task MarkAsFailedAsync(
            Guid messageId,
            string errorMessage,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                FailedMessageIds.Add(messageId);
                var message = _messages.Find(m => m.Id == messageId);
                if (message is not null)
                {
                    message.Status = OutboxMessageStatus.Failed;
                    message.Error = errorMessage;
                    message.RetryCount++;
                }
            }

            _ = _markingEvent.Release();
            return Task.CompletedTask;
        }

        public Task MarkAsFailedAsync(
            Guid messageId,
            string errorMessage,
            DateTimeOffset? nextRetryAt,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                FailedMessageIds.Add(messageId);
                var message = _messages.Find(m => m.Id == messageId);
                if (message is not null)
                {
                    message.Status = OutboxMessageStatus.Failed;
                    message.Error = errorMessage;
                    message.RetryCount++;
                    message.NextRetryAt = IgnoreNextRetryAt ? null : nextRetryAt;
                }
            }

            _ = _markingEvent.Release();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            _markingEvent.Dispose();
            _pollEvent.Dispose();
            _healthCheckEvent.Dispose();
            _pendingCountEvent.Dispose();
            _failedFetchEvent.Dispose();
        }
    }

    private sealed class DefaultCountOutboxRepository : IOutboxRepository, IDisposable
    {
        private readonly List<OutboxMessage> _messages = [];
        private readonly object _lock = new();
        private readonly SemaphoreSlim _completionEvent = new(0, int.MaxValue);

        public async Task WaitForCompletionAsync(int count, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (var i = 0; i < count; i++)
            {
                await _completionEvent.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public Task AddAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                _messages.Add(message);
            }

            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<OutboxMessage>> GetPendingAsync(
            int batchSize,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                var messages = _messages.Where(m => m.Status == OutboxMessageStatus.Pending).Take(batchSize).ToList();

                foreach (var msg in messages)
                {
                    msg.Status = OutboxMessageStatus.Processing;
                }

                return Task.FromResult<IReadOnlyList<OutboxMessage>>(messages);
            }
        }

        public Task MarkAsCompletedAsync(Guid messageId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_lock)
            {
                var message = _messages.Find(m => m.Id == messageId);
                if (message is { } found)
                {
                    found.Status = OutboxMessageStatus.Completed;
                }
            }

            _ = _completionEvent.Release();
            return Task.CompletedTask;
        }

        public Task MarkAsFailedAsync(
            Guid messageId,
            string errorMessage,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;

        public Task MarkAsDeadLetterAsync(
            Guid messageId,
            string errorMessage,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;

        public Task<int> DeleteCompletedAsync(TimeSpan olderThan, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyList<OutboxMessage>> GetFailedForRetryAsync(
            int maxRetryCount,
            int batchSize,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<IReadOnlyList<OutboxMessage>>([]);

        public void Dispose() => _completionEvent.Dispose();
    }

    private sealed class InMemoryMessageTransport : IMessageTransport
    {
        public List<OutboxMessage> SentMessages { get; } = [];
        public int BatchSendCallCount { get; private set; }

        public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            SentMessages.Add(message);
            return Task.CompletedTask;
        }

        public Task SendBatchAsync(IEnumerable<OutboxMessage> messages, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            BatchSendCallCount++;
            SentMessages.AddRange(messages);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// A <see cref="FakeTimeProvider"/> that signals every timer it creates, so a test can advance the clock only
    /// after the processor has started its polling delay.
    /// </summary>
    private sealed class TimerSignalingTimeProvider : FakeTimeProvider, IDisposable
    {
        private readonly SemaphoreSlim _timerCreated = new(0, int.MaxValue);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _ = _timerCreated.Release();
            return timer;
        }

        public Task WaitForTimerAsync(CancellationToken cancellationToken) =>
            _timerCreated.WaitAsync(cancellationToken);

        public void Dispose() => _timerCreated.Dispose();
    }

    /// <summary>
    /// A transport whose single and batch sends always fail and record the time of every attempt.
    /// </summary>
    private sealed class TimedFailingMessageTransport(TimeProvider timeProvider) : IMessageTransport
    {
        public ConcurrentQueue<DateTimeOffset> Attempts { get; } = new();

        [SuppressMessage(
            "Usage",
            "NE0009:Method or local function has a CancellationToken parameter but does not check for cancellation at the start of its body",
            Justification = "This recording test double must record the call before honoring cancellation, so tests can assert that the call happened even when the token is already cancelled."
        )]
        public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            Attempts.Enqueue(timeProvider.GetUtcNow());
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Simulated transport failure");
        }

        [SuppressMessage(
            "Usage",
            "NE0009:Method or local function has a CancellationToken parameter but does not check for cancellation at the start of its body",
            Justification = "This recording test double must record the call before honoring cancellation, so tests can assert that the call happened even when the token is already cancelled."
        )]
        public Task SendBatchAsync(IEnumerable<OutboxMessage> messages, CancellationToken cancellationToken = default)
        {
            Attempts.Enqueue(timeProvider.GetUtcNow());
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Simulated batch transport failure");
        }
    }

    private sealed class FailingMessageTransport : IMessageTransport
    {
        private readonly int _failCount;
        private int _attemptCount;

        public FailingMessageTransport(int failCount) => _failCount = failCount;

        public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var attempt = Interlocked.Increment(ref _attemptCount);
            if (attempt <= _failCount)
            {
                throw new InvalidOperationException($"Simulated transport failure on attempt {attempt}");
            }

            return Task.CompletedTask;
        }

        public Task SendBatchAsync(
            IEnumerable<OutboxMessage> messages,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    private sealed class BatchFailingMessageTransport : IMessageTransport
    {
        public int IndividualSendCallCount { get; private set; }

        public Task SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IndividualSendCallCount++;
            return Task.CompletedTask;
        }

        public Task SendBatchAsync(
            IEnumerable<OutboxMessage> messages,
            CancellationToken cancellationToken = default
        ) => throw new InvalidOperationException("Batch send failed");
    }

    private sealed class SlowMessageTransport : IMessageTransport
    {
        private readonly TimeSpan _delay;

        public List<OutboxMessage> SentMessages { get; } = [];

        public SlowMessageTransport(TimeSpan delay) => _delay = delay;

        public async Task SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
            SentMessages.Add(message);
        }

        public Task SendBatchAsync(
            IEnumerable<OutboxMessage> messages,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    // Test event types used as EventTypeOverrides dictionary keys
    private sealed record TestOutboxEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record CriticalEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record SlowEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record BatchEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record PriorityEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record NullOverrideEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed record OtherEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class FakeHostApplicationLifetime : IHostApplicationLifetime
    {
        // A pre-cancelled token signals that the application has already started,
        // causing ExecuteAsync to proceed immediately without allocating a CancellationTokenSource.
        private static readonly CancellationToken s_startedToken = new(canceled: true);

        public CancellationToken ApplicationStarted => s_startedToken;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }

    private sealed class PendingStartLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _startedCts = new();

        // Not yet cancelled: ExecuteAsync will block until SignalStarted() is called.
        public CancellationToken ApplicationStarted => _startedCts.Token;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void Dispose() => _startedCts.Dispose();

        public void StopApplication() { }

        public void SignalStarted() => _startedCts.Cancel();
    }
}
