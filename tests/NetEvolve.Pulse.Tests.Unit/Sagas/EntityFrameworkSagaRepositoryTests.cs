namespace NetEvolve.Pulse.Tests.Unit.Sagas;

using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NetEvolve.Extensions.TUnit;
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

    private EntityFrameworkSagaRepository<TState> Repository<TState>(
        SagaDbContext context,
        JsonSerializerOptions? options = null
    )
        where TState : class, ISagaState => new(context, _time, options);

    [Test]
    public async Task LoadAsync_UnknownId_ReturnsNull()
    {
        await using var context = new SagaDbContext(_options);

        _ = await Assert.That(await Repository<FirstState>(context).LoadAsync(SagaId)).IsNull();
    }

    [Test]
    public async Task SaveAsync_InsertsThenUpdates_AndRefreshesOnlyUpdatedAt()
    {
        await using (var context = new SagaDbContext(_options))
        {
            await Repository<FirstState>(context).SaveAsync(SagaId, new FirstState { Count = 1 });
        }

        _time.Advance(TimeSpan.FromMinutes(5));

        await using (var context = new SagaDbContext(_options))
        {
            await Repository<FirstState>(context).SaveAsync(SagaId, new FirstState { Count = 2 });
        }

        await using var verify = new SagaDbContext(_options);
        var state = await Repository<FirstState>(verify).LoadAsync(SagaId);
        var entity = await verify.Set<SagaStateEntity>().SingleAsync();

        _ = await Assert.That(state!.Count).IsEqualTo(2);
        _ = await Assert.That(entity.SagaType).IsEqualTo(typeof(FirstState).FullName!);
        _ = await Assert.That(entity.CreatedAt).IsEqualTo(Start);
        _ = await Assert.That(entity.UpdatedAt).IsEqualTo(Start.AddMinutes(5));
    }

    [Test]
    public async Task SaveAsync_SameContext_LeavesNothingTrackedAndSeesExternalChanges()
    {
        await using var context = new SagaDbContext(_options);
        var repository = Repository<FirstState>(context);

        await repository.SaveAsync(SagaId, new FirstState { Count = 1 });

        await using (var other = new SagaDbContext(_options))
        {
            await Repository<FirstState>(other).SaveAsync(SagaId, new FirstState { Count = 7 });
        }

        var state = await repository.LoadAsync(SagaId);

        _ = await Assert.That(state!.Count).IsEqualTo(7);
        _ = await Assert.That(context.ChangeTracker.Entries().Count()).IsEqualTo(0);
    }

    [Test]
    public async Task DeleteAsync_RemovesOnlyOwnSagaType()
    {
        await using var context = new SagaDbContext(_options);
        await Repository<FirstState>(context).SaveAsync(SagaId, new FirstState { Count = 1 });
        await Repository<SecondState>(context).SaveAsync(SagaId, new SecondState { Name = "synthetic" });

        await Repository<FirstState>(context).DeleteAsync(SagaId);

        _ = await Assert.That(await Repository<FirstState>(context).LoadAsync(SagaId)).IsNull();
        var other = await Repository<SecondState>(context).LoadAsync(SagaId);
        _ = await Assert.That(other!.Name).IsEqualTo("synthetic");
    }

    [Test]
    public async Task DeleteAsync_UnknownId_DoesNotThrow()
    {
        await using var context = new SagaDbContext(_options);

        await Repository<FirstState>(context).DeleteAsync(SagaId);

        _ = await Assert.That(await context.Set<SagaStateEntity>().CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task SaveAsync_NullState_Throws()
    {
        await using var context = new SagaDbContext(_options);

        _ = await Assert
            .That(() => Repository<FirstState>(context).SaveAsync(SagaId, null!))
            .Throws<ArgumentNullException>();
    }

    [Test]
    public async Task SaveAsync_SourceGeneratedOptions_AreUsed()
    {
        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = StateContext.Default,
        };
        await using var context = new SagaDbContext(_options);
        var repository = Repository<FirstState>(context, serializerOptions);

        await repository.SaveAsync(SagaId, new FirstState { Count = 3 });

        var entity = await context.Set<SagaStateEntity>().AsNoTracking().SingleAsync();
        _ = await Assert.That(entity.StateJson).IsEqualTo("""{"count":3}""");
        _ = await Assert.That((await repository.LoadAsync(SagaId))!.Count).IsEqualTo(3);
    }

    [Test]
    public async Task UseEntityFrameworkRepository_ReplacesInMemoryRepository()
    {
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddDbContext<SagaDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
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
        await repository.SaveAsync(SagaId, new FirstState { Count = 4 });

        _ = await Assert.That(repository).IsTypeOf<EntityFrameworkSagaRepository<FirstState>>();
        var entity = await scope
            .ServiceProvider.GetRequiredService<SagaDbContext>()
            .Set<SagaStateEntity>()
            .SingleAsync();
        _ = await Assert.That(entity.StateJson).IsEqualTo("""{"count":4}""");
    }

    [Test]
    public async Task Configuration_UsesCompositePrimaryKey()
    {
        await using var context = new SagaDbContext(_options);

        var key = context.Model.FindEntityType(typeof(SagaStateEntity))!.FindPrimaryKey()!;

        _ = await Assert.That(string.Join(",", key.Properties.Select(p => p.Name))).IsEqualTo("SagaType,CorrelationId");
    }

    internal sealed class SagaDbContext(DbContextOptions<SagaDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            _ = modelBuilder.ApplyConfiguration(new SagaStateEntityConfiguration());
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
