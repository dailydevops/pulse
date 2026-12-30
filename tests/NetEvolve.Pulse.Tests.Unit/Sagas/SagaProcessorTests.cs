namespace NetEvolve.Pulse.Tests.Unit.Sagas;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Sagas;
using TUnit.Core;

[TestGroup("Sagas")]
public sealed class SagaProcessorTests
{
    private static readonly Guid SagaId = new("5f0f4a52-9d6b-4b8a-8a57-2f3c8b1d9e10");

    private static ServiceProvider Build(
        Action<IServiceCollection>? configure = null,
        Action<SagaBuilder>? sagas = null
    )
    {
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSingleton<Journal>();
        _ = services.AddPulse(c =>
            c.AddSagas(s =>
            {
                _ = s.RegisterSaga<CountingSaga, CountingState>();
                sagas?.Invoke(s);
            })
        );
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static async Task PublishAsync<TEvent>(
        ServiceProvider provider,
        TEvent message,
        CancellationToken cancellationToken
    )
        where TEvent : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scope = provider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await scope
                .ServiceProvider.GetRequiredService<IMediator>()
                .PublishAsync(message, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static Task<CountingState?> LoadAsync(ServiceProvider provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return provider.GetRequiredService<ISagaRepository<CountingState>>().LoadAsync(SagaId, cancellationToken);
    }

    private static Step NewStep() => new() { SagaId = SagaId };

    [Test]
    public async Task PublishAsync_SelfHandlingSaga_LoadsAndPersistsState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build();

        await PublishAsync(provider, NewStep(), cancellationToken);
        await PublishAsync(provider, NewStep(), cancellationToken);

        var state = await LoadAsync(provider, cancellationToken);
        _ = await Assert.That(state!.Count).IsEqualTo(2);
    }

    [Test]
    public async Task PublishAsync_RegisteredHandlers_AreAllInvokedOnSameSaga(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
        {
            _ = s.AddScoped<ISagaHandler<CountingSaga, Step>, ExtraHandler>();
            _ = s.AddScoped<ISagaHandler<CountingSaga, Step>, ExtraHandler>();
        });

        await PublishAsync(provider, NewStep(), cancellationToken);

        var state = await LoadAsync(provider, cancellationToken);
        _ = await Assert.That(state!.Count).IsEqualTo(21);
    }

    [Test]
    public async Task PublishAsync_SelfHandlingSagaAlsoRegisteredAsHandler_IsInvokedOnce(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddScoped<ISagaHandler<CountingSaga, Step>, CountingSaga>());

        await PublishAsync(provider, NewStep(), cancellationToken);

        var state = await LoadAsync(provider, cancellationToken);
        _ = await Assert.That(state!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_CompletionPolicySatisfied_RemovesState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddSingleton<ISagaCompletionPolicy<CountingState>, AfterTwo>());

        await PublishAsync(provider, NewStep(), cancellationToken);
        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNotNull();

        await PublishAsync(provider, NewStep(), cancellationToken);
        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
    }

    [Test]
    public async Task PublishAsync_RunsSagasAfterRegularHandlers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<IEventDispatcher, SequentialEventDispatcher>();
            _ = s.AddScoped<IEventHandler<Step>, RegularHandler>();
        });

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert
            .That(provider.GetRequiredService<Journal>().Entries)
            .IsEquivalentTo(["regular", "saga"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_RegularHandlerFails_DoesNotRunSaga(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddScoped<IEventHandler<Step>, FailingHandler>());

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep(), cancellationToken));

        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
    }

    [Test]
    public async Task PublishAsync_EmptySagaId_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build();

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, new Step(), cancellationToken)
        );

        _ = await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task PublishAsync_EventNotStartingTheSaga_IsIgnoredWithoutState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddScoped<ISagaHandler<CountingSaga, Follow>, FollowHandler>());

        await PublishAsync(provider, new Follow { SagaId = SagaId }, cancellationToken);
        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();

        await PublishAsync(provider, NewStep(), cancellationToken);
        await PublishAsync(provider, new Follow { SagaId = SagaId }, cancellationToken);
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(101);
    }

    [Test]
    public async Task PublishAsync_OneSagaFails_OtherSagasStillRun(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(
            s => s.AddScoped<ISagaHandler<CountingSaga, Step>, FailingSagaHandler>(),
            s => s.RegisterSaga<SecondSaga, SecondState>()
        );

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep(), cancellationToken));

        var second = await provider
            .GetRequiredService<ISagaRepository<SecondState>>()
            .LoadAsync(SagaId, cancellationToken);
        _ = await Assert.That(second).IsNotNull();
        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
    }

    [Test]
    public async Task PublishAsync_EventWithoutSaga_IsNotAffected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddScoped<IEventInterceptor<Unrelated>, JournalInterceptor>());

        await PublishAsync(provider, new Unrelated(), cancellationToken);

        _ = await Assert.That(provider.GetRequiredService<Journal>().Entries).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_HandlerThrows_DoesNotPersistNewState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddScoped<ISagaHandler<CountingSaga, Step>, FailingSagaHandler>());

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep(), cancellationToken));

        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
    }

    private static ServiceProvider BuildNested(bool completeAfterTwo = false) =>
        Build(s =>
        {
            if (completeAfterTwo)
            {
                _ = s.AddSingleton<ISagaCompletionPolicy<CountingState>, AfterTwo>();
            }

            _ = s.AddSingleton<ISagaRepository<CountingState>, CopyingRepository>();
            _ = s.AddScoped<ISagaHandler<CountingSaga, Trigger>, NestingHandler>();
        });

    [Test]
    public async Task PublishAsync_NestedEventForSameSaga_SharesState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = BuildNested();

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);

        // 1 before the nested publish, 1 by the nested step, 100 after it.
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(102);
    }

    [Test]
    public async Task PublishAsync_NestedEventForSameSaga_OuterFailure_KeepsInnerProgress(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = BuildNested();

        _ = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, new Trigger { SagaId = SagaId, Fail = true }, cancellationToken)
        );

        // The nested level saved the shared state; the change made after it is not saved.
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(2);
    }

    [Test]
    public async Task PublishAsync_NestedEventCompletesSaga_OuterDoesNotSaveAgain(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = BuildNested(completeAfterTwo: true);

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);

        var repository = (CopyingRepository)provider.GetRequiredService<ISagaRepository<CountingState>>();
        _ = await Assert
            .That(repository.Operations)
            .IsEquivalentTo(["save 2", "delete"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_SagaRestartedAfterNestedCompletion_IsNotOverwrittenByOuter(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = BuildNested(completeAfterTwo: true);

        await PublishAsync(provider, new Trigger { SagaId = SagaId, Steps = 2 }, cancellationToken);

        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task RegisterSaga_SharedStateType_Throws() =>
        _ = await Assert
            .That(() => Build(sagas: s => s.RegisterSaga<OtherSaga, CountingState>()))
            .Throws<InvalidOperationException>();

    [Test]
    public async Task InMemorySagaRepository_RoundTripsByCorrelationId(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var repository = new InMemorySagaRepository<CountingState>();
        var state = new CountingState { Count = 3 };

        await repository.SaveAsync(SagaId, state, cancellationToken);

        _ = await Assert.That(await repository.LoadAsync(SagaId, cancellationToken)).IsSameReferenceAs(state);
        _ = await Assert.That(await repository.LoadAsync(Guid.Empty, cancellationToken)).IsNull();

        await repository.DeleteAsync(SagaId, cancellationToken);
        await repository.DeleteAsync(SagaId, cancellationToken);

        _ = await Assert.That(await repository.LoadAsync(SagaId, cancellationToken)).IsNull();
    }

    private sealed class Journal
    {
        public List<string> Entries { get; } = [];
    }

    private abstract class TestEvent : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private abstract class TestSagaEvent : TestEvent, ISagaEvent
    {
        public Guid SagaId { get; init; }
    }

    private sealed class Step : TestSagaEvent;

    private sealed class Trigger : TestSagaEvent
    {
        public int Steps { get; init; } = 1;

        public bool Fail { get; init; }
    }

    private sealed class Follow : TestSagaEvent;

    private sealed class Unrelated : TestEvent;

    private sealed class CountingState : ISagaState
    {
        public int Count { get; set; }
    }

    private sealed class CountingSaga(Journal journal)
        : ISaga<CountingState>,
            ISagaHandler<CountingSaga, Step>,
            ISagaStartedBy<Step>,
            ISagaStartedBy<Trigger>
    {
        public Guid CorrelationId { get; private set; }

        public CountingState State { get; private set; } = new();

        public void Initialize(Guid correlationId, CountingState state) =>
            (CorrelationId, State) = (correlationId, state);

        public Task HandleAsync(CountingSaga saga, Step message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Count++;
            journal.Entries.Add("saga");
            return Task.CompletedTask;
        }
    }

    private sealed class OtherSaga : ISaga<CountingState>
    {
        public Guid CorrelationId => default;

        public CountingState State { get; } = new();

        public void Initialize(Guid correlationId, CountingState state) { }
    }

    private sealed class SecondState : ISagaState;

    private sealed class SecondSaga : ISaga<SecondState>, ISagaHandler<SecondSaga, Step>, ISagaStartedBy<Step>
    {
        public Guid CorrelationId { get; private set; }

        public SecondState State { get; private set; } = new();

        public void Initialize(Guid correlationId, SecondState state) =>
            (CorrelationId, State) = (correlationId, state);

        public Task HandleAsync(SecondSaga saga, Step message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FollowHandler : ISagaHandler<CountingSaga, Follow>
    {
        public Task HandleAsync(CountingSaga saga, Follow message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Count += 100;
            return Task.CompletedTask;
        }
    }

    private sealed class ExtraHandler : ISagaHandler<CountingSaga, Step>
    {
        public Task HandleAsync(CountingSaga saga, Step message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Count += 10;
            return Task.CompletedTask;
        }
    }

    private sealed class FailingSagaHandler : ISagaHandler<CountingSaga, Step>
    {
        public Task HandleAsync(CountingSaga saga, Step message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class NestingHandler(IMediator mediator) : ISagaHandler<CountingSaga, Trigger>
    {
        public async Task HandleAsync(CountingSaga saga, Trigger message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Count++;
            for (var i = 0; i < message.Steps; i++)
            {
                await mediator.PublishAsync(NewStep(), cancellationToken).ConfigureAwait(false);
            }

            saga.State.Count += 100;

            if (message.Fail)
            {
                throw new InvalidOperationException("boom");
            }
        }
    }

    private sealed class CopyingRepository : ISagaRepository<CountingState>
    {
        private readonly Dictionary<Guid, int> _counts = [];

        public List<string> Operations { get; } = [];

        public Task<CountingState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(
                _counts.TryGetValue(correlationId, out var count) ? new CountingState { Count = count } : null
            );

        public Task SaveAsync(Guid correlationId, CountingState state, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _counts[correlationId] = state.Count;
            Operations.Add($"save {state.Count}");
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            _ = _counts.Remove(correlationId);
            Operations.Add("delete");
            return Task.CompletedTask;
        }
    }

    private sealed class AfterTwo : ISagaCompletionPolicy<CountingState>
    {
        public bool IsComplete(CountingState state) => state.Count >= 2;
    }

    private sealed class RegularHandler(Journal journal) : IEventHandler<Step>
    {
        public async Task HandleAsync(Step message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.Yield();
            journal.Entries.Add("regular");
        }
    }

    private sealed class FailingHandler : IEventHandler<Step>
    {
        public Task HandleAsync(Step message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom");
    }

    private sealed class JournalInterceptor(Journal journal) : IEventInterceptor<Unrelated>
    {
        public Task HandleAsync(
            Unrelated message,
            Func<Unrelated, CancellationToken, Task> handler,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Entries.Add("intercepted");
            return handler(message, cancellationToken);
        }
    }
}
