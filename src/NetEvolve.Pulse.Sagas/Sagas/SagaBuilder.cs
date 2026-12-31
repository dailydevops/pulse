namespace NetEvolve.Pulse.Sagas;

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

/// <summary>
/// Configures sagas.
/// </summary>
public sealed class SagaBuilder
{
    internal SagaBuilder(IServiceCollection services) => Services = services;

    /// <summary>
    /// Gets the service collection, for registering saga handlers, completion policies and repositories.
    /// </summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers a saga. Registering the same saga twice has no effect.
    /// </summary>
    /// <typeparam name="TSaga">The saga type.</typeparam>
    /// <typeparam name="TState">The saga state type. Each saga needs its own.</typeparam>
    /// <returns>This builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">Another saga already uses <typeparamref name="TState"/>.</exception>
    public SagaBuilder RegisterSaga<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TSaga,
        TState
    >()
        where TSaga : class, ISaga<TState>
        where TState : class, ISagaState, new()
    {
        var existing = Services
            .Where(d => d.ServiceType == typeof(SagaRegistration))
            .Select(d => (SagaRegistration)d.ImplementationInstance!)
            .FirstOrDefault(r => r.StateType == typeof(TState));

        if (existing is not null)
        {
            return existing.SagaType == typeof(TSaga)
                ? this
                : throw new InvalidOperationException(
                    $"Sagas '{existing.SagaType.Name}' and '{typeof(TSaga).Name}' share the state type '{typeof(TState).Name}'. Each saga needs its own state type."
                );
        }

        _ = Services.AddSingleton<SagaRegistration>(new SagaRegistration<TSaga, TState>());
        Services.TryAddTransient<TSaga>();

        return this;
    }
}
