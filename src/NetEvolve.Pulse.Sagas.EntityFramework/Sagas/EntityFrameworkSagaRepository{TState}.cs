namespace NetEvolve.Pulse.Sagas;

using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;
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
/// Every operation uses its own context, so pending changes of the caller's context are never
/// saved. In turn, saga state does not share a context or transaction with other data of the application. There is
/// no optimistic concurrency: concurrent updates of one saga instance overwrite each other.
/// </para>
/// <para>
/// Trimmed and NativeAOT applications must supply <see cref="JsonSerializerOptions"/> whose
/// <see cref="JsonSerializerOptions.TypeInfoResolver"/> is a source-generated context covering
/// <typeparamref name="TState"/>.
/// </para>
/// </remarks>
public sealed class EntityFrameworkSagaRepository<TState> : ISagaRepository<TState>
    where TState : class, ISagaState
{
    private static readonly string SagaType = typeof(TState).FullName!;

    private readonly Func<CancellationToken, Task<DbContext>> _createContext;
    private readonly TimeProvider _timeProvider;
    private readonly JsonSerializerOptions _serializerOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="EntityFrameworkSagaRepository{TState}"/> class.
    /// </summary>
    /// <param name="createContext">
    /// Creates a new context which stores the saga state, for example through an <c>IDbContextFactory</c>. The
    /// repository disposes it.
    /// </param>
    /// <param name="timeProvider">Provides the timestamps of the records.</param>
    /// <param name="serializerOptions">The options used to serialize the state. The repository works on a copy, which
    /// ignores <see cref="JsonSerializerOptions.DefaultIgnoreCondition"/> and writes default and <see langword="null"/> values, too.
    /// </param>
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "MakeReadOnly only uses reflection while JsonSerializer.IsReflectionEnabledByDefault is true, a feature switch that is false in trimmed and NativeAOT applications."
    )]
    [UnconditionalSuppressMessage(
        "AOT",
        "IL3050:RequiresDynamicCode",
        Justification = "MakeReadOnly only uses reflection while JsonSerializer.IsReflectionEnabledByDefault is true, a feature switch that is false in trimmed and NativeAOT applications."
    )]
    public EntityFrameworkSagaRepository(
        [FromKeyedServices(SagaEntityFrameworkExtensions.ServiceKey)]
            Func<CancellationToken, Task<DbContext>> createContext,
        TimeProvider timeProvider,
        [FromKeyedServices(SagaEntityFrameworkExtensions.ServiceKey)] JsonSerializerOptions? serializerOptions = null
    )
    {
        ArgumentNullException.ThrowIfNull(createContext);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _createContext = createContext;
        _timeProvider = timeProvider;
        // A copy, so that making it read-only never affects the instance of the application.
        // Every value is written, otherwise an omitted one reloads as the initializer of the state property.
        _serializerOptions = new JsonSerializerOptions(serializerOptions ?? new JsonSerializerOptions())
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };

        // Adds the reflection resolver to options without one, unless reflection is disabled.
        _serializerOptions.MakeReadOnly(populateMissingResolver: true);
    }

    /// <inheritdoc />
    public async Task<TState?> LoadAsync(Guid correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var context = await _createContext(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var entity = await FindAsync(context, correlationId, cancellationToken).ConfigureAwait(false);

            return entity is null ? null : JsonSerializer.Deserialize(entity.StateJson, GetTypeInfo());
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(Guid correlationId, TState state, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(state);

        var json = JsonSerializer.Serialize(state, GetTypeInfo());
        var now = _timeProvider.GetUtcNow();

        var context = await _createContext(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var entity = await FindAsync(context, correlationId, cancellationToken).ConfigureAwait(false);
            if (entity is null)
            {
                _ = context
                    .Set<SagaStateEntity>()
                    .Add(
                        new SagaStateEntity
                        {
                            SagaType = SagaType,
                            CorrelationId = correlationId,
                            StateJson = json,
                            CreatedAt = now,
                            UpdatedAt = now,
                        }
                    );
            }
            else
            {
                entity.StateJson = json;
                entity.UpdatedAt = now;
            }

            _ = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid correlationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var context = await _createContext(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var entity = await FindAsync(context, correlationId, cancellationToken).ConfigureAwait(false);
            if (entity is not null)
            {
                _ = context.Set<SagaStateEntity>().Remove(entity);
                try
                {
                    _ = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateConcurrencyException exception)
                {
                    // Removing a missing saga is not an error, so only a record that still exists is a failure.
                    context.ChangeTracker.Clear();

                    if (await FindAsync(context, correlationId, cancellationToken).ConfigureAwait(false) is not null)
                    {
                        // Not "throw;", which compiles to a branch no test can reach after an await.
                        ExceptionDispatchInfo.Capture(exception).Throw();
                    }
                }
            }
        }
    }

    private static ValueTask<SagaStateEntity?> FindAsync(
        DbContext context,
        Guid correlationId,
        CancellationToken cancellationToken
    ) => context.Set<SagaStateEntity>().FindAsync([SagaType, correlationId], cancellationToken);

#if NET11_0_OR_GREATER
    private JsonTypeInfo<TState> GetTypeInfo() => _serializerOptions.GetTypeInfo<TState>();
#else
    private JsonTypeInfo<TState> GetTypeInfo() => (JsonTypeInfo<TState>)_serializerOptions.GetTypeInfo(typeof(TState));
#endif
}
