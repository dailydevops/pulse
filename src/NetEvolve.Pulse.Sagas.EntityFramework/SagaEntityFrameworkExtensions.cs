namespace NetEvolve.Pulse;

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetEvolve.Pulse.Sagas;

/// <summary>
/// Extension methods storing saga state with Entity Framework Core.
/// </summary>
public static class SagaEntityFrameworkExtensions
{
    internal const string ServiceKey = "NetEvolve.Pulse.Sagas.EntityFramework";

    /// <summary>
    /// Stores the state of all sagas in <typeparamref name="TContext"/>, using
    /// <see cref="EntityFrameworkSagaRepository{TState}"/>.
    /// </summary>
    /// <typeparam name="TContext">
    /// The context. It must be registered separately and apply <see cref="SagaStateEntityConfiguration"/>.
    /// </typeparam>
    /// <param name="builder">The saga builder.</param>
    /// <param name="serializerOptions">
    /// The options used to serialize saga state, for example with a source-generated context.
    /// </param>
    /// <returns>The saga builder for chaining.</returns>
    public static SagaBuilder UseEntityFrameworkRepository<TContext>(
        this SagaBuilder builder,
        JsonSerializerOptions? serializerOptions = null
    )
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);

        var services = builder.Services;
        services.TryAddSingleton(TimeProvider.System);
        _ = services.AddKeyedScoped<DbContext>(ServiceKey, (provider, _) => provider.GetRequiredService<TContext>());
        _ = services.AddKeyedSingleton(ServiceKey, serializerOptions ?? new JsonSerializerOptions());
        _ = services
            .RemoveAll(typeof(ISagaRepository<>))
            .AddScoped(typeof(ISagaRepository<>), typeof(EntityFrameworkSagaRepository<>));

        return builder;
    }
}
