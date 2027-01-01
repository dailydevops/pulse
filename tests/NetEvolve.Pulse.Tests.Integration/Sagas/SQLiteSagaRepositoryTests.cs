namespace NetEvolve.Pulse.Tests.Integration.Sagas;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Sagas;

/// <summary>
/// Runs the Entity Framework saga repository against a real SQLite database, driven through <see cref="IMediator"/>.
/// </summary>
[TestGroup("Sagas")]
[TestGroup("SQLite")]
[Timeout(60_000)]
public sealed class SQLiteSagaRepositoryTests
{
    [Test]
    public async Task Saga_PersistsAcrossScopesAndIsRemovedOnCompletion(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var database = Path.Combine(Path.GetTempPath(), $"pulse-saga-{Guid.NewGuid():N}.db");
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddDbContextFactory<SagaContext>(o => o.UseSqlite($"Data Source={database};Pooling=False"));
        _ = services.AddPulse(c =>
            c.AddSagas(s => s.RegisterSaga<CounterSaga, CounterState>().UseEntityFrameworkRepository<SagaContext>())
        );
        _ = services.AddSingleton<ISagaCompletionPolicy<CounterState>, ThreeSteps>();

        try
        {
            var provider = services.BuildServiceProvider(validateScopes: true);
            await using (provider.ConfigureAwait(false))
            {
                var scope = provider.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    var context = scope.ServiceProvider.GetRequiredService<SagaContext>();
                    _ = await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
                }

                var sagaId = Guid.NewGuid();

                await PublishAsync(provider, sagaId, cancellationToken).ConfigureAwait(false);
                await PublishAsync(provider, sagaId, cancellationToken).ConfigureAwait(false);
                var running = await LoadAsync(provider, sagaId, cancellationToken).ConfigureAwait(false);

                await PublishAsync(provider, sagaId, cancellationToken).ConfigureAwait(false);
                var completed = await LoadAsync(provider, sagaId, cancellationToken).ConfigureAwait(false);

                _ = await Assert.That(running!.Count).IsEqualTo(2);
                _ = await Assert.That(completed).IsNull();
            }
        }
        finally
        {
            File.Delete(database);
        }
    }

    private static async Task PublishAsync(ServiceProvider provider, Guid sagaId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scope = provider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            await mediator.PublishAsync(new Step { SagaId = sagaId }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<CounterState?> LoadAsync(
        ServiceProvider provider,
        Guid sagaId,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var scope = provider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope
                .ServiceProvider.GetRequiredService<ISagaRepository<CounterState>>()
                .LoadAsync(sagaId, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private sealed class SagaContext(DbContextOptions<SagaContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            _ = modelBuilder.ApplyConfiguration(new SagaStateEntityConfiguration());
    }

    private sealed class Step : ISagaEvent
    {
        public Guid SagaId { get; init; }
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class CounterState : ISagaState
    {
        public int Count { get; set; }
    }

    private sealed class CounterSaga : ISaga<CounterState>, ISagaHandler<CounterSaga, Step>, ISagaStartedBy<Step>
    {
        public Guid CorrelationId { get; private set; }

        public CounterState State { get; private set; } = new();

        public void Initialize(Guid correlationId, CounterState state) =>
            (CorrelationId, State) = (correlationId, state);

        public Task HandleAsync(CounterSaga saga, Step message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            saga.State.Count++;
            return Task.CompletedTask;
        }
    }

    private sealed class ThreeSteps : ISagaCompletionPolicy<CounterState>
    {
        public bool IsComplete(CounterState state) => state.Count >= 3;
    }
}
