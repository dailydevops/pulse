namespace NetEvolve.Pulse.Tests.Unit.Dispatchers;

using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Dispatchers")]
public class ParallelEventDispatcherTests
{
    [Test]
    public async Task DispatchAsync_WithMultipleHandlers_InvokesAllHandlers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dispatcher = new ParallelEventDispatcher();
        var testEvent = new TestEvent();
        var invokedHandlers = new List<int>();
        var handlers = new List<IEventHandler<TestEvent>>
        {
            new TestEventHandler(1, invokedHandlers),
            new TestEventHandler(2, invokedHandlers),
            new TestEventHandler(3, invokedHandlers),
        };

        await dispatcher
            .DispatchAsync(
                testEvent,
                handlers,
                async (handler, evt, ct) => await handler.HandleAsync(evt, ct).ConfigureAwait(false),
                cancellationToken
            )
            .ConfigureAwait(false);

        using (Assert.Multiple())
        {
            _ = await Assert.That(invokedHandlers).Count().IsEqualTo(3);
            _ = await Assert.That(invokedHandlers).Contains(1);
            _ = await Assert.That(invokedHandlers).Contains(2);
            _ = await Assert.That(invokedHandlers).Contains(3);
        }
    }

    [Test]
    public async Task DispatchAsync_WithNoHandlers_CompletesSuccessfully(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dispatcher = new ParallelEventDispatcher();
        var testEvent = new TestEvent();
        var handlers = Array.Empty<IEventHandler<TestEvent>>();

        await dispatcher
            .DispatchAsync(
                testEvent,
                handlers,
                async (handler, evt, ct) => await handler.HandleAsync(evt, ct).ConfigureAwait(false),
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    [Test]
    public async Task DispatchAsync_WithSingleHandler_InvokesHandler(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dispatcher = new ParallelEventDispatcher();
        var testEvent = new TestEvent();
        var invokedHandlers = new List<int>();
        var handlers = new List<IEventHandler<TestEvent>> { new TestEventHandler(1, invokedHandlers) };

        await dispatcher
            .DispatchAsync(
                testEvent,
                handlers,
                async (handler, evt, ct) => await handler.HandleAsync(evt, ct).ConfigureAwait(false),
                cancellationToken
            )
            .ConfigureAwait(false);

        _ = await Assert.That(invokedHandlers).HasSingleItem();
    }

    [Test]
    public async Task DispatchAsync_WithCancellation_RespectsToken(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dispatcher = new ParallelEventDispatcher();
        var testEvent = new TestEvent();
        var invokedHandlers = new List<int>();
        var handlers = new List<IEventHandler<TestEvent>> { new TestEventHandler(1, invokedHandlers) };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await cts.CancelAsync().ConfigureAwait(false);

        _ = await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await dispatcher
                .DispatchAsync(
                    testEvent,
                    handlers,
                    async (handler, evt, ct) => await handler.HandleAsync(evt, ct).ConfigureAwait(false),
                    cts.Token
                )
                .ConfigureAwait(false)
        );
    }

    private sealed class TestEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class TestEventHandler : IEventHandler<TestEvent>
    {
        private readonly int _id;
        private readonly List<int> _invokedHandlers;

        public TestEventHandler(int id, List<int> invokedHandlers)
        {
            _id = id;
            _invokedHandlers = invokedHandlers;
        }

        public Task HandleAsync(TestEvent message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lock (_invokedHandlers)
            {
                _invokedHandlers.Add(_id);
            }
            return Task.CompletedTask;
        }
    }

    [Test]
    public async Task DispatchAsync_MoreHandlersThanProcessors_StartsAllConcurrently(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var count = Environment.ProcessorCount + 1;
        var started = 0;
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlers = Enumerable
            .Range(0, count)
            .Select(i => (IEventHandler<TestEvent>)new TestEventHandler(i, []))
            .ToArray();

        // Every handler waits until all of them run, so a cap on concurrency would never finish
        await new ParallelEventDispatcher()
            .DispatchAsync(
                new TestEvent(),
                handlers,
                async (_, _, token) =>
                {
                    if (Interlocked.Increment(ref started) == count)
                    {
                        _ = allStarted.TrySetResult();
                    }

                    await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
                },
                cancellationToken
            )
            .ConfigureAwait(false);

        _ = await Assert.That(started).IsEqualTo(count);
    }

    [Test]
    public async Task DispatchAsync_CanceledWhileHandlersRun_ThrowsAfterAllHandlersFinished(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var finished = 0;
        IEventHandler<TestEvent>[] handlers = [new TestEventHandler(1, []), new TestEventHandler(2, [])];

        _ = await Assert
            .That(() =>
                new ParallelEventDispatcher().DispatchAsync(
                    new TestEvent(),
                    handlers,
                    async (_, _, _) =>
                    {
                        await source.CancelAsync().ConfigureAwait(false);
                        _ = Interlocked.Increment(ref finished);
                        throw new InvalidOperationException("failed");
                    },
                    source.Token
                )
            )
            .Throws<OperationCanceledException>();

        _ = await Assert.That(finished).IsEqualTo(2);
    }
}
