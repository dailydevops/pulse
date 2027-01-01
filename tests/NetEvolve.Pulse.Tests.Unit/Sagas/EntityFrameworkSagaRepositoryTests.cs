namespace NetEvolve.Pulse.Tests.Unit.Sagas;

using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Sagas;
using TUnit.Core;

[TestGroup("Sagas")]
public sealed partial class EntityFrameworkSagaRepositoryTests
{
    private static readonly Guid SagaId = new("0a6f6c5e-2f57-4c1b-9d1e-8b3a4f7c2d11");
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly DbContextOptions<SagaDbContext> _options = new DbContextOptionsBuilder<SagaDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options;

    private readonly FakeTimeProvider _time = new(Start);

    private static Func<CancellationToken, Task<DbContext>> Contexts(DbContextOptions<SagaDbContext> options) =>
        cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult<DbContext>(new SagaDbContext(options));
        };

    private EntityFrameworkSagaRepository<TState> Repository<TState>(JsonSerializerOptions? options = null)
        where TState : class, ISagaState => new(Contexts(_options), _time, options);

    [Test]
    public async Task LoadAsync_UnknownId_ReturnsNull(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert.That(await Repository<FirstState>().LoadAsync(SagaId, cancellationToken)).IsNull();
    }

    [Test]
    public async Task SaveAsync_InsertsThenUpdates_AndRefreshesOnlyUpdatedAt(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await Repository<FirstState>().SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);

        _time.Advance(TimeSpan.FromMinutes(5));

        await Repository<FirstState>().SaveAsync(SagaId, new FirstState { Count = 2 }, cancellationToken);

        await using var verify = new SagaDbContext(_options);
        var state = await Repository<FirstState>().LoadAsync(SagaId, cancellationToken);
        var entity = await verify.Set<SagaStateEntity>().SingleAsync(cancellationToken);

        _ = await Assert.That(state!.Count).IsEqualTo(2);
        _ = await Assert.That(entity.SagaType).IsEqualTo(typeof(FirstState).FullName!);
        _ = await Assert.That(entity.CreatedAt).IsEqualTo(Start);
        _ = await Assert.That(entity.UpdatedAt).IsEqualTo(Start.AddMinutes(5));
    }

    [Test]
    public async Task DeleteAsync_RemovesOnlyOwnSagaType(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await Repository<FirstState>().SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        await Repository<SecondState>().SaveAsync(SagaId, new SecondState { Name = "synthetic" }, cancellationToken);

        await Repository<FirstState>().DeleteAsync(SagaId, cancellationToken);

        _ = await Assert.That(await Repository<FirstState>().LoadAsync(SagaId, cancellationToken)).IsNull();
        var other = await Repository<SecondState>().LoadAsync(SagaId, cancellationToken);
        _ = await Assert.That(other!.Name).IsEqualTo("synthetic");
    }

    [Test]
    public async Task DeleteAsync_UnknownId_DoesNotThrow(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new SagaDbContext(_options);

        await Repository<FirstState>().DeleteAsync(SagaId, cancellationToken);

        _ = await Assert.That(await context.Set<SagaStateEntity>().CountAsync(cancellationToken)).IsEqualTo(0);
    }

    [Test]
    public async Task SaveAsync_NullState_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() => Repository<FirstState>().SaveAsync(SagaId, null!, cancellationToken))
            .Throws<ArgumentNullException>();
    }

    [Test]
    public async Task SaveAsync_SourceGeneratedOptions_AreUsed(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = StateContext.Default,
        };
        await using var context = new SagaDbContext(_options);
        var repository = Repository<FirstState>(serializerOptions);

        await repository.SaveAsync(SagaId, new FirstState { Count = 3 }, cancellationToken);

        var entity = await context.Set<SagaStateEntity>().AsNoTracking().SingleAsync(cancellationToken);
        _ = await Assert.That(entity.StateJson).IsEqualTo("""{"count":3}""");
        _ = await Assert.That((await repository.LoadAsync(SagaId, cancellationToken))!.Count).IsEqualTo(3);
    }

    [Test]
    public async Task UseEntityFrameworkRepository_ReplacesInMemoryRepository(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddDbContextFactory<SagaDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        _ = services.AddPulse(c =>
            c.AddSagas(s =>
                s.UseEntityFrameworkRepository<SagaDbContext>(
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }
                )
            )
        );

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISagaRepository<FirstState>>();
        await repository.SaveAsync(SagaId, new FirstState { Count = 4 }, cancellationToken);

        _ = await Assert.That(repository).IsTypeOf<EntityFrameworkSagaRepository<FirstState>>();
        var entity = await scope
            .ServiceProvider.GetRequiredService<SagaDbContext>()
            .Set<SagaStateEntity>()
            .SingleAsync(cancellationToken);
        _ = await Assert.That(entity.StateJson).IsEqualTo("""{"count":4}""");
    }

    [Test]
    public async Task Configuration_UsesCompositePrimaryKey(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new SagaDbContext(_options);

        var key = context.Model.FindEntityType(typeof(SagaStateEntity))!.FindPrimaryKey()!;

        _ = await Assert.That(string.Join(",", key.Properties.Select(p => p.Name))).IsEqualTo("SagaType,CorrelationId");
    }

    [Test]
    public async Task SaveAsync_RepeatedWithSameInstance_Upserts(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new SagaDbContext(_options);
        var repository = Repository<FirstState>();
        var state = new FirstState { Count = 1 };

        await repository.SaveAsync(SagaId, state, cancellationToken);
        state.Count = 2;
        await repository.SaveAsync(SagaId, state, cancellationToken);
        state.Count = 3;
        await repository.SaveAsync(SagaId, state, cancellationToken);
        var saved = await repository.LoadAsync(SagaId, cancellationToken);

        await repository.DeleteAsync(SagaId, cancellationToken);
        await repository.SaveAsync(SagaId, state, cancellationToken);

        _ = await Assert.That(saved!.Count).IsEqualTo(3);
        _ = await Assert.That(await context.Set<SagaStateEntity>().CountAsync(cancellationToken)).IsEqualTo(1);
    }

    [Test]
    public async Task PublishAsync_NestedPublishes_SaveEveryLevel(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddDbContextFactory<SagaDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        _ = services.AddPulse(c =>
            c.AddSagas(s =>
                s.RegisterSaga<RepublishingSaga, FirstState>().UseEntityFrameworkRepository<SagaDbContext>()
            )
        );

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        await scope
            .ServiceProvider.GetRequiredService<IMediator>()
            .PublishAsync(new Step { SagaId = SagaId }, cancellationToken);

        var state = await scope
            .ServiceProvider.GetRequiredService<ISagaRepository<FirstState>>()
            .LoadAsync(SagaId, cancellationToken);
        _ = await Assert.That(state!.Count).IsEqualTo(3);
    }

    [Test]
    public async Task Constructor_NullArguments_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() => new EntityFrameworkSagaRepository<FirstState>(null!, _time))
            .Throws<ArgumentNullException>()
            .WithParameterName("createContext");
        _ = await Assert
            .That(() => new EntityFrameworkSagaRepository<FirstState>(Contexts(_options), null!))
            .Throws<ArgumentNullException>()
            .WithParameterName("timeProvider");
    }

    [Test]
    public async Task Operations_CancelledToken_ThrowAndChangeNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var repository = Repository<FirstState>();
        await repository.SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        var cancelled = new CancellationToken(canceled: true);

        _ = await Assert.That(() => repository.LoadAsync(SagaId, cancelled)).Throws<OperationCanceledException>();
        _ = await Assert
            .That(() => repository.SaveAsync(SagaId, new FirstState { Count = 2 }, cancelled))
            .Throws<OperationCanceledException>();
        _ = await Assert.That(() => repository.DeleteAsync(SagaId, cancelled)).Throws<OperationCanceledException>();
        _ = await Assert.That((await repository.LoadAsync(SagaId, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task SaveAndDelete_SaveChangesFails_PropagateAndKeepStoredState(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var failure = new FailingSaveChanges();
        var options = new DbContextOptionsBuilder<SagaDbContext>(_options).AddInterceptors(failure).Options;
        var repository = new EntityFrameworkSagaRepository<FirstState>(Contexts(options), _time);
        await repository.SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        failure.Enabled = true;

        _ = await Assert
            .That(() => repository.SaveAsync(SagaId, new FirstState { Count = 2 }, cancellationToken))
            .Throws<DbUpdateException>();
        _ = await Assert.That(() => repository.DeleteAsync(SagaId, cancellationToken)).Throws<DbUpdateException>();
        _ = await Assert.That((await repository.LoadAsync(SagaId, cancellationToken))!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task LoadAsync_InvalidStateJson_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new SagaDbContext(_options);
        var repository = Repository<FirstState>();
        await repository.SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        var entity = await context.Set<SagaStateEntity>().SingleAsync(cancellationToken);
        entity.StateJson = "not json";
        _ = await context.SaveChangesAsync(cancellationToken);

        _ = await Assert.That(() => repository.LoadAsync(SagaId, cancellationToken)).Throws<JsonException>();
    }

    [Test]
    public async Task UseEntityFrameworkRepository_ClosedRegistration_TakesPrecedence(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSingleton<ISagaRepository<SecondState>, InMemorySagaRepository<SecondState>>();
        _ = services.AddPulse(c => c.AddSagas(s => s.UseEntityFrameworkRepository<SagaDbContext>()));

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        _ = await Assert
            .That(scope.ServiceProvider.GetRequiredService<ISagaRepository<SecondState>>())
            .IsTypeOf<InMemorySagaRepository<SecondState>>();
    }

    [Test]
    public async Task NullBuilders_Throw(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert
            .That(() => SagaEntityFrameworkExtensions.UseEntityFrameworkRepository<SagaDbContext>(null!))
            .Throws<ArgumentNullException>()
            .WithParameterName("builder");
        _ = await Assert
            .That(() => new SagaStateEntityConfiguration().Configure(null!))
            .Throws<ArgumentNullException>()
            .WithParameterName("builder");
    }

    [Test]
    public async Task Configuration_MapsTableAndColumnConstraints(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = new ModelBuilder();
        _ = builder.ApplyConfiguration(new SagaStateEntityConfiguration());

        var entity = builder.Model.FindEntityType(typeof(SagaStateEntity))!;

        _ = await Assert.That(entity.GetSchema()).IsEqualTo("pulse");
        _ = await Assert.That(entity.GetTableName()).IsEqualTo("SagaState");
        _ = await Assert.That(entity.FindProperty(nameof(SagaStateEntity.SagaType))!.GetMaxLength()).IsEqualTo(400);
        _ = await Assert.That(entity.FindProperty(nameof(SagaStateEntity.StateJson))!.IsNullable).IsFalse();
    }

    [Test]
    public async Task SerializerOptions_NotPassed_UsesOptionsFromDependencyInjection(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (json, applicationOptions) = await SaveThroughRegistrationAsync(
            JsonNamingPolicy.CamelCase,
            null,
            cancellationToken
        );

        _ = await Assert.That(json).IsEqualTo("""{"count":5}""");
        _ = await Assert.That(applicationOptions.IsReadOnly).IsFalse();
    }

    [Test]
    public async Task SerializerOptions_Passed_WinOverDependencyInjection(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var explicitOptions = new JsonSerializerOptions();
        var (json, applicationOptions) = await SaveThroughRegistrationAsync(
            JsonNamingPolicy.CamelCase,
            explicitOptions,
            cancellationToken
        );

        _ = await Assert.That(json).IsEqualTo("""{"Count":5}""");
        _ = await Assert.That(explicitOptions.IsReadOnly).IsFalse();
        _ = await Assert.That(applicationOptions.IsReadOnly).IsFalse();
    }

    [Test]
    public async Task SerializerOptions_NothingConfigured_UsesDefaults(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (json, _) = await SaveThroughRegistrationAsync(null, null, cancellationToken);

        _ = await Assert.That(json).IsEqualTo("""{"Count":5}""");
    }

    [Test]
    public async Task SaveAndDelete_DoNotSavePendingChangesOfTheCaller(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        var database = Guid.NewGuid().ToString();
        _ = services.AddDbContextFactory<SagaDbContext>(o => o.UseInMemoryDatabase(database));
        _ = services.AddPulse(c => c.AddSagas(s => s.UseEntityFrameworkRepository<SagaDbContext>()));

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var callerContext = scope.ServiceProvider.GetRequiredService<SagaDbContext>();
        var note = callerContext.Add(new Note { Id = 1 });
        var repository = scope.ServiceProvider.GetRequiredService<ISagaRepository<FirstState>>();

        await repository.SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        await repository.SaveAsync(SagaId, new FirstState { Count = 2 }, cancellationToken);
        await repository.DeleteAsync(SagaId, cancellationToken);

        _ = await Assert.That(note.State).IsEqualTo(EntityState.Added);
        await using var verify = await provider
            .GetRequiredService<IDbContextFactory<SagaDbContext>>()
            .CreateDbContextAsync(cancellationToken);
        _ = await Assert.That(await verify.Set<Note>().CountAsync(cancellationToken)).IsEqualTo(0);
    }

    [Test]
    public async Task UseEntityFrameworkRepository_ContextFactoryNotRegistered_FailsWithHint(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddDbContext<SagaDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        _ = services.AddPulse(c => c.AddSagas(s => s.UseEntityFrameworkRepository<SagaDbContext>()));

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        _ = await Assert
            .That(() => scope.ServiceProvider.GetRequiredService<ISagaRepository<FirstState>>())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("AddDbContextFactory<SagaDbContext>", StringComparison.Ordinal);
    }

    private static async Task<(string Json, JsonSerializerOptions ApplicationOptions)> SaveThroughRegistrationAsync(
        JsonNamingPolicy? applicationNaming,
        JsonSerializerOptions? explicitOptions,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddLogging();
        var database = Guid.NewGuid().ToString();
        _ = services.AddDbContextFactory<SagaDbContext>(o => o.UseInMemoryDatabase(database));
        _ = services.AddPulse(c => c.AddSagas(s => s.UseEntityFrameworkRepository<SagaDbContext>(explicitOptions)));
        if (applicationNaming is not null)
        {
            _ = services.Configure<JsonSerializerOptions>(o => o.PropertyNamingPolicy = applicationNaming);
        }

        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();

        await scope
            .ServiceProvider.GetRequiredService<ISagaRepository<FirstState>>()
            .SaveAsync(SagaId, new FirstState { Count = 5 }, cancellationToken);
        var entity = await scope
            .ServiceProvider.GetRequiredService<SagaDbContext>()
            .Set<SagaStateEntity>()
            .SingleAsync(cancellationToken);

        return (entity.StateJson, provider.GetRequiredService<IOptions<JsonSerializerOptions>>().Value);
    }

    [Test]
    [Arguments(JsonIgnoreCondition.WhenWritingDefault)]
    [Arguments(JsonIgnoreCondition.WhenWritingNull)]
    public async Task SaveAsync_OptionsIgnoringValues_RoundTripsDefaultAndNull(
        JsonIgnoreCondition condition,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var serializerOptions = new JsonSerializerOptions { DefaultIgnoreCondition = condition };
        var repository = Repository<CountdownState>(serializerOptions);

        await repository.SaveAsync(SagaId, new CountdownState { Remaining = 0, Reason = null }, cancellationToken);
        var state = await repository.LoadAsync(SagaId, cancellationToken);

        _ = await Assert.That(state!.Remaining).IsEqualTo(0);
        _ = await Assert.That(state.Reason).IsNull();
        _ = await Assert.That(serializerOptions.DefaultIgnoreCondition).IsEqualTo(condition);
    }

    [Test]
    public async Task DeleteAsync_DeletedConcurrently_Succeeds(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new BeforeSaveChanges();
        var options = new DbContextOptionsBuilder<SagaDbContext>(_options).AddInterceptors(interceptor).Options;
        var repository = new EntityFrameworkSagaRepository<FirstState>(Contexts(options), _time);
        await repository.SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        interceptor.Action = token => Repository<FirstState>().DeleteAsync(SagaId, token);

        await repository.DeleteAsync(SagaId, cancellationToken);

        _ = await Assert.That(await repository.LoadAsync(SagaId, cancellationToken)).IsNull();
    }

    [Test]
    public async Task DeleteAsync_ConcurrencyFailureWhileRecordExists_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new BeforeSaveChanges();
        var options = new DbContextOptionsBuilder<SagaDbContext>(_options).AddInterceptors(interceptor).Options;
        var repository = new EntityFrameworkSagaRepository<FirstState>(Contexts(options), _time);
        await repository.SaveAsync(SagaId, new FirstState { Count = 1 }, cancellationToken);
        interceptor.Action = _ => throw new DbUpdateConcurrencyException("synthetic conflict");

        _ = await Assert
            .That(() => repository.DeleteAsync(SagaId, cancellationToken))
            .Throws<DbUpdateConcurrencyException>();
    }

    private sealed class Step : ISagaEvent
    {
        public Guid SagaId { get; init; }
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class RepublishingSaga(IMediator mediator)
        : ISaga<FirstState>,
            ISagaHandler<RepublishingSaga, Step>,
            ISagaStartedBy<Step>
    {
        public Guid CorrelationId { get; private set; }

        public FirstState State { get; private set; } = new();

        public void Initialize(Guid correlationId, FirstState state) => (CorrelationId, State) = (correlationId, state);

        public Task HandleAsync(RepublishingSaga saga, Step message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return ++saga.State.Count < 3
                ? mediator.PublishAsync(new Step { SagaId = saga.CorrelationId }, cancellationToken)
                : Task.CompletedTask;
        }
    }

    private sealed class FailingSaveChanges : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Enabled ? throw new DbUpdateException("synthetic failure") : ValueTask.FromResult(result);
        }
    }

    private sealed class BeforeSaveChanges : SaveChangesInterceptor
    {
        public Func<CancellationToken, Task>? Action { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Action is not null)
            {
                await Action(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
    }

    internal sealed class SagaDbContext(DbContextOptions<SagaDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            _ = modelBuilder.ApplyConfiguration(new SagaStateEntityConfiguration());
            _ = modelBuilder.Entity<Note>();
        }
    }

    internal sealed class Note
    {
        public int Id { get; set; }
    }

    internal sealed class CountdownState : ISagaState
    {
        public int Remaining { get; set; } = 3;

        public string? Reason { get; set; } = "pending";
    }

    internal sealed class FirstState : ISagaState
    {
        public int Count { get; set; }
    }

    internal sealed class SecondState : ISagaState
    {
        public string? Name { get; set; }
    }

    [JsonSerializable(typeof(FirstState))]
    private sealed partial class StateContext : JsonSerializerContext;
}
