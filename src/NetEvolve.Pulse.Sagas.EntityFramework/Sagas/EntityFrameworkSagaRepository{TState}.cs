namespace NetEvolve.Pulse.Sagas;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// <see cref="ISagaRepository{TState}"/> which persists saga state as JSON through Entity Framework Core.
/// </summary>
/// <typeparam name="TState">The type of the saga state.</typeparam>
/// <remarks>
/// <para>
/// The <see cref="DbContext"/> must apply <see cref="SagaStateEntityConfiguration"/>. Records are identified by the
/// full name of <typeparamref name="TState"/> and the correlation identifier; renaming or moving the state type
/// orphans existing records.
/// </para>
/// <para>
/// <see cref="SaveAsync"/> and <see cref="DeleteAsync"/> call <c>SaveChangesAsync</c>, which also writes all other
/// pending changes of the context. Use an explicit transaction to make them atomic with later changes. There is no
/// optimistic concurrency: concurrent updates of one saga instance overwrite each other.
/// </para>
/// <para>
/// Trimmed and NativeAOT applications must pass <see cref="JsonSerializerOptions"/> whose
/// <see cref="JsonSerializerOptions.TypeInfoResolver"/> is a source-generated context covering
/// <typeparamref name="TState"/>.
/// </para>
/// </remarks>
public sealed class EntityFrameworkSagaRepository<TState> : ISagaRepository<TState>
    where TState : class, ISagaState
{
    private static readonly string SagaType = typeof(TState).FullName!;

    private readonly DbContext _context;
    private readonly TimeProvider _timeProvider;
    private readonly JsonSerializerOptions _serializerOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntityFrameworkSagaRepository{TState}"/> class.
    /// </summary>
    /// <param name="context">The context which stores the saga state.</param>
    /// <param name="timeProvider">Provides the timestamps of the records.</param>
    /// <param name="serializerOptions">The options used to serialize the state.</param>
    public EntityFrameworkSagaRepository(
        [FromKeyedServices(SagaEntityFrameworkExtensions.ServiceKey)] DbContext context,
        TimeProvider timeProvider,
        [FromKeyedServices(SagaEntityFrameworkExtensions.ServiceKey)] JsonSerializerOptions? serializerOptions = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _context = context;
        _timeProvider = timeProvider;
        _serializerOptions = WithDefaultResolver(serializerOptions ?? new JsonSerializerOptions());
    }

    /// <inheritdoc />
    public async Task<TState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Not tracked, so a long-living context never serves stale state.
        var entity = await _context
            .Set<SagaStateEntity>()
            .AsNoTracking()
            .SingleOrDefaultAsync(e => e.SagaType == SagaType && e.CorrelationId == correlationId, cancellationToken)
            .ConfigureAwait(false);

        return entity is null ? null : JsonSerializer.Deserialize(entity.StateJson, GetTypeInfo());
    }

    /// <inheritdoc />
    public async Task SaveAsync(Guid correlationId, TState state, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);

        var json = JsonSerializer.Serialize(state, GetTypeInfo());
        var now = _timeProvider.GetUtcNow();
        var entity = await FindAsync(correlationId, cancellationToken).ConfigureAwait(false);

        if (entity is null)
        {
            entity = new SagaStateEntity
            {
                SagaType = SagaType,
                CorrelationId = correlationId,
                StateJson = json,
                CreatedAt = now,
                UpdatedAt = now,
            };
            _ = _context.Set<SagaStateEntity>().Add(entity);
        }
        else
        {
            entity.StateJson = json;
            entity.UpdatedAt = now;
        }

        await SaveChangesAndDetachAsync(entity, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var entity = await FindAsync(correlationId, cancellationToken).ConfigureAwait(false);
        if (entity is not null)
        {
            _ = _context.Set<SagaStateEntity>().Remove(entity);
            await SaveChangesAndDetachAsync(entity, cancellationToken).ConfigureAwait(false);
        }
    }

    private ValueTask<SagaStateEntity?> FindAsync(Guid correlationId, CancellationToken cancellationToken) =>
        _context.Set<SagaStateEntity>().FindAsync([SagaType, correlationId], cancellationToken);

    private async Task SaveChangesAndDetachAsync(SagaStateEntity entity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            _ = await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Neither a stale copy nor a failed change must stay in the caller's context.
            _context.Entry(entity).State = EntityState.Detached;
        }
    }

    private JsonTypeInfo<TState> GetTypeInfo() => (JsonTypeInfo<TState>)_serializerOptions.GetTypeInfo(typeof(TState));

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "Guarded by JsonSerializer.IsReflectionEnabledByDefault, a feature switch that is false in trimmed and NativeAOT applications, so the reflection resolver is never rooted there."
    )]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:RequiresDynamicCode",
        Justification = "Guarded by JsonSerializer.IsReflectionEnabledByDefault, a feature switch that is false in trimmed and NativeAOT applications, so the reflection resolver is never rooted there."
    )]
    private static JsonSerializerOptions WithDefaultResolver(JsonSerializerOptions options)
    {
        if (options.TypeInfoResolver is not null || !JsonSerializer.IsReflectionEnabledByDefault)
        {
            return options;
        }

        // Copy instead of mutating, the configured instance may be shared or already read-only.
        return new JsonSerializerOptions(options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    }
}
