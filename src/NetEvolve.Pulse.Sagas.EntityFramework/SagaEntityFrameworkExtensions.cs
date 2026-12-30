namespace NetEvolve.Pulse;

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NetEvolve.Pulse.Sagas;

/// <summary>
/// Extension methods storing saga state with Entity Framework Core.
/// </summary>
public static class SagaEntityFrameworkExtensions
{
    internal const string ServiceKey = "NetEvolve.Pulse.Sagas.EntityFramework";

    // The members which IDbContextFactory<TContext> requires to be preserved when trimming.
    private const DynamicallyAccessedMemberTypes ContextMembers =
        DynamicallyAccessedMemberTypes.PublicConstructors
        | DynamicallyAccessedMemberTypes.NonPublicConstructors
        | DynamicallyAccessedMemberTypes.PublicProperties;

    /// <summary>
    /// Stores the state of all sagas in <typeparamref name="TContext"/>, using
    /// <see cref="EntityFrameworkSagaRepository{TState}"/>. Every operation uses its own context.
    /// </summary>
    /// <typeparam name="TContext">
    /// The context. It must apply <see cref="SagaStateEntityConfiguration"/> and have an
    /// <see cref="IDbContextFactory{TContext}"/> registered, for example with <c>AddDbContextFactory</c>.
    /// </typeparam>
    /// <param name="builder">The saga builder.</param>
    /// <param name="serializerOptions">
    /// The options used to serialize saga state, for example with a source-generated context. If omitted, the
    /// <see cref="IOptions{TOptions}"/> of <see cref="JsonSerializerOptions"/> configured in the application apply.
    /// </param>
    /// <returns>The saga builder for chaining.</returns>
    public static SagaBuilder UseEntityFrameworkRepository<[DynamicallyAccessedMembers(ContextMembers)] TContext>(
        this SagaBuilder builder,
        JsonSerializerOptions? serializerOptions = null
    )
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);

        var services = builder.Services;
        services.TryAddSingleton(TimeProvider.System);
        _ = services.AddKeyedScoped(ServiceKey, (provider, _) => CreateContextDelegate<TContext>(provider));
        _ = services.AddKeyedSingleton(ServiceKey, (provider, _) =>
            serializerOptions ?? provider.GetRequiredService<IOptions<JsonSerializerOptions>>().Value
        );
        _ = services
            .RemoveAll(typeof(ISagaRepository<>))
            .AddScoped(typeof(ISagaRepository<>), typeof(EntityFrameworkSagaRepository<>));

        return builder;
    }

    private static Func<CancellationToken, Task<DbContext>> CreateContextDelegate<
        [DynamicallyAccessedMembers(ContextMembers)] TContext
    >(IServiceProvider provider)
        where TContext : DbContext
    {
        var factory = provider.GetService<IDbContextFactory<TContext>>()
            ?? throw new InvalidOperationException(
                $"No IDbContextFactory<{typeof(TContext).Name}> is registered. Register one with services.AddDbContextFactory<{typeof(TContext).Name}>(...)."
            );

        return async cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            return await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        };
    }
}
