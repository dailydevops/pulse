namespace NetEvolve.Pulse.Tests.Unit.Sagas;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Sagas;
using TUnit.Core;

[TestGroup("Sagas")]
public sealed class SagaHandlerResolutionTests
{
    [Test]
    public async Task PublishAsync_creates_a_separate_handler_once(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var counter = new Counter();
        var services = new ServiceCollection();
        _ = services.AddLogging().AddSingleton(counter);
        _ = services.AddPulse(c =>
            c.AddSagas(s =>
            {
                _ = s.RegisterSaga<PingSaga, PingState>();
                _ = s.Services.AddTransient<ISagaHandler<PingSaga, Ping>, PingHandler>();
            })
        );
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        await scope
            .ServiceProvider.GetRequiredService<IMediator>()
            .PublishAsync(new Ping { SagaId = Guid.NewGuid() }, cancellationToken);

        _ = await Assert.That(counter.Created).IsEqualTo(1);
    }

    // A container without IServiceProviderIsService can only be asked by resolving the handlers.
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Handles_ContainerWithoutIsService_ResolvesTheHandlers(bool registered)
    {
        var services = new ServiceCollection();
        _ = services.AddSingleton(new Counter());
        if (registered)
        {
            _ = services.AddTransient<ISagaHandler<PingSaga, Ping>, PingHandler>();
        }

        await using var provider = services.BuildServiceProvider();

        var handles = new SagaRegistration<PingSaga, PingState>().Handles<Ping>(new PlainProvider(provider));

        _ = await Assert.That(handles).IsEqualTo(registered);
    }

    // The container reports an open generic registration as present even if its constraints exclude the event.
    [Test]
    public async Task PublishAsync_OpenGenericHandlerWithUnmatchedConstraint_KeepsNoState(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddPulse(c =>
            c.AddSagas(s =>
            {
                _ = s.RegisterSaga<PingSaga, PingState>();
                _ = s.Services.AddTransient(typeof(ISagaHandler<,>), typeof(MarkedHandler<,>));
            })
        );
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var sagaId = Guid.NewGuid();

        await scope
            .ServiceProvider.GetRequiredService<IMediator>()
            .PublishAsync(new Ping { SagaId = sagaId }, cancellationToken);

        var repository = scope.ServiceProvider.GetRequiredService<ISagaRepository<PingState>>();
        _ = await Assert.That(await repository.LoadAsync(sagaId, cancellationToken)).IsNull();
    }

    private interface IMarked;

    private sealed class MarkedHandler<TSaga, TEvent> : ISagaHandler<TSaga, TEvent>
        where TEvent : ISagaEvent, IMarked
    {
        public Task HandleAsync(TSaga saga, TEvent message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class PlainProvider(IServiceProvider inner) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IServiceProviderIsService) ? null : inner.GetService(serviceType);
    }

    private sealed class Counter
    {
        public int Created { get; set; }
    }

    private sealed class PingHandler : ISagaHandler<PingSaga, Ping>
    {
        public PingHandler(Counter counter) => counter.Created++;

        public Task HandleAsync(PingSaga saga, Ping message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.CompletedTask;
        }
    }

    private sealed class Ping : ISagaEvent
    {
        public Guid SagaId { get; init; }

        public string? CausationId { get; set; }

        public string? CorrelationId { get; set; }

        public string Id { get; init; } = Guid.NewGuid().ToString();

        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class PingState : ISagaState;

    private sealed class PingSaga : ISaga<PingState>, ISagaStartedBy<Ping>
    {
        public Guid CorrelationId { get; private set; }

        public PingState State { get; private set; } = new();

        public void Initialize(Guid correlationId, PingState state) => (CorrelationId, State) = (correlationId, state);
    }
}
