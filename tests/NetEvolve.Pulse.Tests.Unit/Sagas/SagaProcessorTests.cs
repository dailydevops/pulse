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

    private static async Task PublishAsync<TEvent>(ServiceProvider provider, TEvent message)
        where TEvent : IEvent
    {
        var scope = provider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await scope.ServiceProvider.GetRequiredService<IMediator>().PublishAsync(message).ConfigureAwait(false);
        }
    }

    private static Task<CountingState?> LoadAsync(ServiceProvider provider) =>
        provider.GetRequiredService<ISagaRepository<CountingState>>().LoadAsync(SagaId);

    private static Step NewStep() => new() { SagaId = SagaId };

    [Test]
    public async Task PublishAsync_SelfHandlingSaga_LoadsAndPersistsState()
    {
        await using var provider = Build();

        await PublishAsync(provider, NewStep());
        await PublishAsync(provider, NewStep());

        var state = await LoadAsync(provider);
        _ = await Assert.That(state!.Count).IsEqualTo(2);
    }

    [Test]
    public async Task PublishAsync_RegisteredHandlers_AreAllInvokedOnSameSaga()
    {
        await using var provider = Build(s =>
        {
            _ = s.AddScoped<ISagaHandler<CountingSaga, Step>, ExtraHandler>();
            _ = s.AddScoped<ISagaHandler<CountingSaga, Step>, ExtraHandler>();
        });

        await PublishAsync(provider, NewStep());

        var state = await LoadAsync(provider);
        _ = await Assert.That(state!.Count).IsEqualTo(21);
    }

    [Test]
    public async Task PublishAsync_SelfHandlingSagaAlsoRegisteredAsHandler_IsInvokedOnce()
    {
        await using var provider = Build(s => s.AddScoped<ISagaHandler<CountingSaga, Step>, CountingSaga>());

        await PublishAsync(provider, NewStep());

        var state = await LoadAsync(provider);
        _ = await Assert.That(state!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_CompletionPolicySatisfied_RemovesState()
    {
        await using var provider = Build(s => s.AddSingleton<ISagaCompletionPolicy<CountingState>, AfterTwo>());

        await PublishAsync(provider, NewStep());
        _ = await Assert.That(await LoadAsync(provider)).IsNotNull();

        await PublishAsync(provider, NewStep());
        _ = await Assert.That(await LoadAsync(provider)).IsNull();
    }

    [Test]
    public async Task PublishAsync_RunsSagasAfterRegularHandlers()
    {
        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<IEventDispatcher, SequentialEventDispatcher>();
            _ = s.AddScoped<IEventHandler<Step>, RegularHandler>();
        });

        await PublishAsync(provider, NewStep());

        _ = await Assert
            .That(provider.GetRequiredService<Journal>().Entries)
            .IsEquivalentTo(["regular", "saga"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_RegularHandlerFails_DoesNotRunSaga()
    {
        await using var provider = Build(s => s.AddScoped<IEventHandler<Step>, FailingHandler>());

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep()));

        _ = await Assert.That(await LoadAsync(provider)).IsNull();
    }

    [Test]
    public async Task PublishAsync_EmptySagaId_Throws()
    {
        await using var provider = Build();

        var exception = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, new Step()));

        _ = await Assert.That(exception!.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task PublishAsync_EventNotStartingTheSaga_IsIgnoredWithoutState()
    {
        await using var provider = Build(s => s.AddScoped<ISagaHandler<CountingSaga, Follow>, FollowHandler>());

        await PublishAsync(provider, new Follow { SagaId = SagaId });
        _ = await Assert.That(await LoadAsync(provider)).IsNull();

        await PublishAsync(provider, NewStep());
        await PublishAsync(provider, new Follow { SagaId = SagaId });
        _ = await Assert.That((await LoadAsync(provider))!.Count).IsEqualTo(101);
    }

    [Test]
    public async Task PublishAsync_OneSagaFails_OtherSagasStillRun()
    {
        await using var provider = Build(
            s => s.AddScoped<ISagaHandler<CountingSaga, Step>, FailingSagaHandler>(),
            s => s.RegisterSaga<SecondSaga, SecondState>()
        );

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep()));

        var second = await provider.GetRequiredService<ISagaRepository<SecondState>>().LoadAsync(SagaId);
        _ = await Assert.That(second).IsNotNull();
        _ = await Assert.That(await LoadAsync(provider)).IsNull();
    }

    [Test]
    public async Task PublishAsync_NestedEventForSameSaga_OuterFailure_SavesNothing()
    {
        await using var provider = Build(s =>
        {
            _ = s.AddScoped<ISagaHandler<CountingSaga, Trigger>, NestingHandler>();
            _ = s.AddScoped<ISagaHandler<CountingSaga, Trigger>, FailingTriggerHandler>();
        });

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, new Trigger { SagaId = SagaId }));

        _ = await Assert.That(await LoadAsync(provider)).IsNull();
    }

    [Test]
    public async Task PublishAsync_EventWithoutSaga_IsNotAffected()
    {
        await using var provider = Build(s => s.AddScoped<IEventInterceptor<Unrelated>, JournalInterceptor>());

        await PublishAsync(provider, new Unrelated());

        _ = await Assert.That(provider.GetRequiredService<Journal>().Entries).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_HandlerThrows_DoesNotPersistNewState()
    {
        await using var provider = Build(s => s.AddScoped<ISagaHandler<CountingSaga, Step>, FailingSagaHandler>());

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep()));

        _ = await Assert.That(await LoadAsync(provider)).IsNull();
    }

    [Test]
    public async Task PublishAsync_NestedEventForSameSaga_KeepsBothChangesAndCompletion()
    {
        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaCompletionPolicy<CountingState>, AfterTwo>();
            _ = s.AddSingleton<ISagaRepository<CountingState>, CopyingRepository>();
            _ = s.AddScoped<ISagaHandler<CountingSaga, Trigger>, NestingHandler>();
        });

        await PublishAsync(provider, new Trigger { SagaId = SagaId });

        // The nested step shares the outer state, so the saga completes with both changes and stays removed.
        _ = await Assert.That(await LoadAsync(provider)).IsNull();
    }

    [Test]
    public async Task RegisterSaga_SharedStateType_Throws()
    {
        _ = await Assert
            .That(() => Build(sagas: s => s.RegisterSaga<OtherSaga, CountingState>()))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task InMemorySagaRepository_RoundTripsByCorrelationId()
    {
        var repository = new InMemorySagaRepository<CountingState>();
        var state = new CountingState { Count = 3 };

        await repository.SaveAsync(SagaId, state);

        _ = await Assert.That(await repository.LoadAsync(SagaId)).IsSameReferenceAs(state);
        _ = await Assert.That(await repository.LoadAsync(Guid.Empty)).IsNull();

        await repository.DeleteAsync(SagaId);
        await repository.DeleteAsync(SagaId);

        _ = await Assert.That(await repository.LoadAsync(SagaId)).IsNull();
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

    private sealed class Trigger : TestSagaEvent;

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

    private sealed class FailingTriggerHandler : ISagaHandler<CountingSaga, Trigger>
    {
        public Task HandleAsync(CountingSaga saga, Trigger message, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("boom");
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
            await mediator.PublishAsync(NewStep(), cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class CopyingRepository : ISagaRepository<CountingState>
    {
        private readonly Dictionary<Guid, int> _counts = [];

        public Task<CountingState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default) =>
            Task.FromResult(
                _counts.TryGetValue(correlationId, out var count) ? new CountingState { Count = count } : null
            );

        public Task SaveAsync(Guid correlationId, CountingState state, CancellationToken cancellationToken = default)
        {
            _counts[correlationId] = state.Count;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default)
        {
            _ = _counts.Remove(correlationId);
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
