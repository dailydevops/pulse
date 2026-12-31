namespace NetEvolve.Pulse.Tests.Unit.Sagas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Internals;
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

    [Test]
    public async Task RegisterSaga_SameSagaTwice_InvokesItOnce(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(sagas: s => s.RegisterSaga<CountingSaga, CountingState>());

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AddSagas_CalledTwice_InvokesSagaOnce(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddPulse(c => c.AddSagas(_ => { })));

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task AddSagas_NullArguments_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IMediatorBuilder? missing = null;
        var builder = new MediatorBuilder(new ServiceCollection());

        _ = await Assert.That(() => missing!.AddSagas(_ => { })).Throws<ArgumentNullException>();
        _ = await Assert.That(() => builder.AddSagas(null!)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task PublishAsync_SagaNotHandlingTheEvent_IsSkipped(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(
            s => Handle<CountingSaga, Trigger>(s, (saga, _, _) => Add(saga, 5)),
            s => s.RegisterSaga<SecondSaga, SecondState>()
        );

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);

        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(5);
        var second = await provider
            .GetRequiredService<ISagaRepository<SecondState>>()
            .LoadAsync(SagaId, cancellationToken);
        _ = await Assert.That(second).IsNull();
    }

    [Test]
    public async Task PublishAsync_SeveralSagasFail_ReportsEveryFailure(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(
            s =>
            {
                _ = Handle<CountingSaga, Step>(s, (_, _, _) => Fail("first"));
                _ = Handle<SecondSaga, Step>(s, (_, _, _) => Fail("second"));
            },
            s => s.RegisterSaga<SecondSaga, SecondState>()
        );

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, NewStep(), cancellationToken)
        );

        _ = await Assert
            .That(exception!.Flatten().InnerExceptions.Select(x => x.Message))
            .IsEquivalentTo(["first", "second"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_SagaEventWithoutHandler_IsNotAffected(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddSingleton<IEventInterceptor<Follow>, AroundInterceptor<Follow>>());

        // No handler exists for Follow, so neither interceptors run nor is the empty SagaId rejected.
        await PublishAsync(provider, new Follow(), cancellationToken);

        _ = await Assert.That(provider.GetRequiredService<Journal>().Entries).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_EventInterceptor_WrapsSagas(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddSingleton<IEventInterceptor<Step>, AroundInterceptor<Step>>());

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert
            .That(provider.GetRequiredService<Journal>().Entries)
            .IsEquivalentTo(["before", "saga", "after"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_EventInterceptorNotCallingNext_SkipsSagas(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s => s.AddSingleton<IEventInterceptor<Step>, SwallowingInterceptor>());

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
    }

    [Test]
    public async Task PublishAsync_CancelledInSagaHandler_PropagatesCancellationAndStops(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var provider = Build(s => Handle<CountingSaga, Step>(s, async (_, _, token) =>
                {
                    await source.CancelAsync().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                }), s => s.RegisterSaga<SecondSaga, SecondState>());

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => PublishAsync(provider, NewStep(), source.Token));

        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
        var second = await provider
            .GetRequiredService<ISagaRepository<SecondState>>()
            .LoadAsync(SagaId, cancellationToken);
        _ = await Assert.That(second).IsNull();
    }

    [Test]
    public async Task PublishAsync_CancelledByRegularHandler_DoesNotRunSaga(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var provider = Build(s => s.AddSingleton<IEventHandler<Step>>(new CancellingHandler(source)));

        _ = await Assert.ThrowsAsync<OperationCanceledException>(() => PublishAsync(provider, NewStep(), source.Token));

        _ = await Assert.That(provider.GetRequiredService<Journal>().Entries).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_LoadFails_DoesNotInvokeHandlers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var repository = new CopyingRepository { FailOn = "load" };
        await using var provider = Build(s => s.AddSingleton<ISagaRepository<CountingState>>(repository));

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, NewStep(), cancellationToken)
        );

        _ = await Assert.That(exception!.InnerException!.Message).IsEqualTo("load failed");
        _ = await Assert.That(provider.GetRequiredService<Journal>().Entries).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_SaveFails_PropagatesAndDoesNotEvaluateCompletion(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var repository = new CopyingRepository { FailOn = "save" };
        var policy = new RecordingPolicy();
        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaRepository<CountingState>>(repository);
            _ = s.AddSingleton<ISagaCompletionPolicy<CountingState>>(policy);
        });

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, NewStep(), cancellationToken)
        );

        _ = await Assert.That(exception!.InnerException!.Message).IsEqualTo("save failed");
        _ = await Assert.That(policy.Evaluated).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_DeleteFails_PropagatesAndKeepsSavedState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var repository = new CopyingRepository { FailOn = "delete" };
        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaRepository<CountingState>>(repository);
            _ = s.AddSingleton<ISagaCompletionPolicy<CountingState>>(new RecordingPolicy { Result = true });
        });

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, NewStep(), cancellationToken)
        );

        _ = await Assert.That(exception!.InnerException!.Message).IsEqualTo("delete failed");
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_CompletionPolicy_SeesStateAfterAllHandlers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var policy = new RecordingPolicy();
        await using var provider = Build(s =>
        {
            _ = Handle<CountingSaga, Step>(s, (saga, _, _) => Add(saga, 10));
            _ = s.AddSingleton<ISagaCompletionPolicy<CountingState>>(policy);
        });

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert.That(policy.Evaluated).IsEquivalentTo([11]);
        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNotNull();
    }

    [Test]
    public async Task PublishAsync_CompletionPolicyThrows_PropagatesAndKeepsSavedState(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
            s.AddSingleton<ISagaCompletionPolicy<CountingState>>(new RecordingPolicy { Throws = true })
        );

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(provider, NewStep(), cancellationToken)
        );

        _ = await Assert.That(exception!.InnerException!.Message).IsEqualTo("policy failed");
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_OuterHandlerCatchesNestedFailure_SavesPartialChangesOfBothLevels(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaRepository<CountingState>, CopyingRepository>();
            _ = Handle<CountingSaga, Step>(s, async (saga, _, _) =>
            {
                await Add(saga, 10).ConfigureAwait(false);
                await Fail("nested").ConfigureAwait(false);
            });
            _ = HandleScoped<CountingSaga, Trigger>(s, sp =>
                async (saga, _, token) =>
                {
                    await Add(saga, 100).ConfigureAwait(false);
                    try
                    {
                        await sp.GetRequiredService<IMediator>().PublishAsync(NewStep(), token).ConfigureAwait(false);
                    }
                    catch (AggregateException)
                    {
                        // Deliberately handled by the outer level.
                    }
                }
            );
        });

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);

        // 100 outer, 1 by the saga and 10 by the handler which failed afterwards on the nested level.
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(111);
    }

    [Test]
    public async Task PublishAsync_NestedChainOverAnotherSaga_FindsTheOuterStateAgain(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var otherId = new Guid("0d4c6a0e-1f7b-4f0a-9a3e-6c2b5d8e7f11");
        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaRepository<CountingState>, CopyingRepository>();
            _ = Handle<CountingSaga, Follow>(s, (saga, _, _) => Add(saga, 100));
            _ = HandleScoped<CountingSaga, Trigger>(s, sp =>
                async (saga, _, token) =>
                {
                    await Add(saga, 1).ConfigureAwait(false);
                    await sp.GetRequiredService<IMediator>()
                        .PublishAsync(new Step { SagaId = otherId }, token)
                        .ConfigureAwait(false);
                }
            );
            _ = HandleScoped<CountingSaga, Step>(s, sp =>
                (_, _, token) => sp.GetRequiredService<IMediator>().PublishAsync(new Follow { SagaId = SagaId }, token)
            );
        });

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);

        var repository = provider.GetRequiredService<ISagaRepository<CountingState>>();
        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(101);
        _ = await Assert.That((await repository.LoadAsync(otherId, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_NonStartingEventAfterNestedCompletion_IsIgnored(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaRepository<CountingState>, CopyingRepository>();
            _ = s.AddSingleton<ISagaCompletionPolicy<CountingState>, AfterTwo>();
            _ = Handle<CountingSaga, Follow>(s, (saga, _, _) => Add(saga, 100));
            _ = HandleScoped<CountingSaga, Trigger>(s, sp =>
                async (saga, _, token) =>
                {
                    await Add(saga, 1).ConfigureAwait(false);
                    var mediator = sp.GetRequiredService<IMediator>();
                    await mediator.PublishAsync(NewStep(), token).ConfigureAwait(false);
                    await mediator.PublishAsync(new Follow { SagaId = SagaId }, token).ConfigureAwait(false);
                }
            );
        });

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);

        var repository = (CopyingRepository)provider.GetRequiredService<ISagaRepository<CountingState>>();
        _ = await Assert
            .That(repository.Operations)
            .IsEquivalentTo(["save 2", "delete"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_PublishStartedButNotAwaited_LoadsFreshStateAfterTheSagaFinished(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var gate = new SemaphoreSlim(0);
        using var published = new SemaphoreSlim(0);
        ServiceProvider? root = null;
        await using var provider = Build(s =>
        {
            _ = s.AddSingleton<ISagaRepository<CountingState>, CopyingRepository>();
            _ = Handle<CountingSaga, Trigger>(s, (saga, message, token) =>
            {
                // Started inside the handler, so it inherits the execution context of the saga.
                _ = Task.Run(
                    async () =>
                    {
                        await gate.WaitAsync(token).ConfigureAwait(false);
                        await PublishAsync(root!, NewStep(), token).ConfigureAwait(false);
                        _ = published.Release();
                    },
                    token
                );
                return Add(saga, 1);
            });
        });
        root = provider;

        await PublishAsync(provider, new Trigger { SagaId = SagaId }, cancellationToken);
        await provider
            .GetRequiredService<ISagaRepository<CountingState>>()
            .SaveAsync(SagaId, new CountingState { Count = 50 }, cancellationToken);
        _ = gate.Release();
        _ = await Assert.That(await published.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)).IsTrue();

        _ = await Assert.That((await LoadAsync(provider, cancellationToken))!.Count).IsEqualTo(51);
    }

    [Test]
    public async Task PublishAsync_WithOutbox_StoresTheEventBeforeTheSagaRuns(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
        {
            _ = s.AddPulse(c => c.AddOutbox());
            _ = s.AddScoped<IEventOutbox, JournalOutbox>();
        });

        await PublishAsync(provider, NewStep(), cancellationToken);

        _ = await Assert
            .That(provider.GetRequiredService<Journal>().Entries)
            .IsEquivalentTo(["outbox", "saga"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_OutboxFails_DoesNotRunSaga(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
        {
            _ = s.AddPulse(c => c.AddOutbox());
            _ = s.AddScoped<IEventOutbox, FailingOutbox>();
        });

        _ = await Assert.ThrowsAsync<AggregateException>(() => PublishAsync(provider, NewStep(), cancellationToken));

        _ = await Assert.That(await LoadAsync(provider, cancellationToken)).IsNull();
    }

    [Test]
    public async Task InMemorySagaRepository_InvalidUse_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var repository = new InMemorySagaRepository<CountingState>();
        var cancelled = new CancellationToken(canceled: true);

        _ = await Assert
            .That(() => repository.SaveAsync(SagaId, null!, cancellationToken))
            .Throws<ArgumentNullException>();
        _ = await Assert.That(() => repository.LoadAsync(SagaId, cancelled)).Throws<OperationCanceledException>();
        _ = await Assert
            .That(() => repository.SaveAsync(SagaId, new CountingState(), cancelled))
            .Throws<OperationCanceledException>();
        _ = await Assert.That(() => repository.DeleteAsync(SagaId, cancelled)).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task PublishAsync_DerivedEvent_DoesNotReachSagaHandlingItsBaseType(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(sagas: s => s.RegisterSaga<BaseEventSaga, BaseEventState>());
        var repository = provider.GetRequiredService<ISagaRepository<BaseEventState>>();

        await PublishAsync(provider, new DerivedEvent { SagaId = SagaId }, cancellationToken);
        _ = await Assert.That(await repository.LoadAsync(SagaId, cancellationToken)).IsNull();

        await PublishAsync(provider, new BaseEvent { SagaId = SagaId }, cancellationToken);
        await PublishAsync(provider, new DerivedEvent { SagaId = SagaId }, cancellationToken);
        _ = await Assert.That((await repository.LoadAsync(SagaId, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_DerivedEvent_IsNotStartingSagaStartedByItsBaseType(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(
            s => Handle<BaseEventSaga, DerivedEvent>(s, (saga, _, _) => Task.CompletedTask),
            s => s.RegisterSaga<BaseEventSaga, BaseEventState>()
        );
        var repository = provider.GetRequiredService<ISagaRepository<BaseEventState>>();

        await PublishAsync(provider, new DerivedEvent { SagaId = SagaId }, cancellationToken);

        _ = await Assert.That(await repository.LoadAsync(SagaId, cancellationToken)).IsNull();
    }

    private class BaseEvent : TestSagaEvent;

    private sealed class DerivedEvent : BaseEvent;

    private sealed class BaseEventState : ISagaState
    {
        public int Count { get; set; }
    }

    private sealed class BaseEventSaga
        : ISaga<BaseEventState>,
            ISagaHandler<BaseEventSaga, BaseEvent>,
            ISagaStartedBy<BaseEvent>
    {
        public Guid CorrelationId { get; private set; }

        public BaseEventState State { get; private set; } = new();

        public void Initialize(Guid correlationId, BaseEventState state) =>
            (CorrelationId, State) = (correlationId, state);

        public Task HandleAsync(BaseEventSaga saga, BaseEvent message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Count++;
            return Task.CompletedTask;
        }
    }

    private static IServiceCollection Handle<TSaga, TEvent>(
        IServiceCollection services,
        Func<TSaga, TEvent, CancellationToken, Task> handle
    )
        where TEvent : ISagaEvent =>
        services.AddSingleton<ISagaHandler<TSaga, TEvent>>(new DelegateHandler<TSaga, TEvent>(handle));

    private static IServiceCollection HandleScoped<TSaga, TEvent>(
        IServiceCollection services,
        Func<IServiceProvider, Func<TSaga, TEvent, CancellationToken, Task>> factory
    )
        where TEvent : ISagaEvent =>
        services.AddScoped<ISagaHandler<TSaga, TEvent>>(sp => new DelegateHandler<TSaga, TEvent>(factory(sp)));

    private static Task Add(CountingSaga saga, int value)
    {
        saga.State.Count += value;
        return Task.CompletedTask;
    }

    private static Task Fail(string message) => Task.FromException(new InvalidOperationException(message));

    private sealed class DelegateHandler<TSaga, TEvent>(Func<TSaga, TEvent, CancellationToken, Task> handle)
        : ISagaHandler<TSaga, TEvent>
        where TEvent : ISagaEvent
    {
        public Task HandleAsync(TSaga saga, TEvent message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return handle(saga, message, cancellationToken);
        }
    }

    private sealed class AroundInterceptor<TEvent>(Journal journal) : IEventInterceptor<TEvent>
        where TEvent : IEvent
    {
        public async Task HandleAsync(
            TEvent message,
            Func<TEvent, CancellationToken, Task> handler,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Entries.Add("before");
            await handler(message, cancellationToken).ConfigureAwait(false);
            journal.Entries.Add("after");
        }
    }

    private sealed class SwallowingInterceptor : IEventInterceptor<Step>
    {
        public Task HandleAsync(
            Step message,
            Func<Step, CancellationToken, Task> handler,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.CompletedTask;
        }
    }

    private sealed class CancellingHandler(CancellationTokenSource source) : IEventHandler<Step>
    {
        public async Task HandleAsync(Step message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await source.CancelAsync().ConfigureAwait(false);
        }
    }

    private sealed class RecordingPolicy : ISagaCompletionPolicy<CountingState>
    {
        public bool Result { get; init; }

        public bool Throws { get; init; }

        public List<int> Evaluated { get; } = [];

        public bool IsComplete(CountingState state)
        {
            Evaluated.Add(state.Count);
            return Throws ? throw new InvalidOperationException("policy failed") : Result;
        }
    }

    private sealed class JournalOutbox(Journal journal) : IEventOutbox
    {
        public Task StoreAsync<TEvent>(TEvent message, CancellationToken cancellationToken = default)
            where TEvent : IEvent
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Entries.Add("outbox");
            return Task.CompletedTask;
        }
    }

    private sealed class FailingOutbox : IEventOutbox
    {
        public Task StoreAsync<TEvent>(TEvent message, CancellationToken cancellationToken = default)
            where TEvent : IEvent
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Fail("outbox");
        }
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

        public string? FailOn { get; init; }

        private void ThrowIf(string operation)
        {
            if (FailOn == operation)
            {
                throw new InvalidOperationException($"{operation} failed");
            }
        }

        public Task<CountingState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIf("load");

            return Task.FromResult(
                _counts.TryGetValue(correlationId, out var count) ? new CountingState { Count = count } : null
            );
        }

        public Task SaveAsync(Guid correlationId, CountingState state, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ThrowIf("save");

            _counts[correlationId] = state.Count;
            Operations.Add($"save {state.Count}");
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ThrowIf("delete");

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
