namespace NetEvolve.Pulse;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Sagas;

/// <summary>
/// Extension methods adding saga support to Pulse.
/// </summary>
public static class SagaMediatorBuilderExtensions
{
    /// <summary>
    /// Adds saga support. <see cref="InMemorySagaRepository{TState}"/> is used unless another
    /// <see cref="ISagaRepository{TState}"/> is registered.
    /// </summary>
    /// <param name="builder">The mediator builder.</param>
    /// <param name="configure">Registers the sagas.</param>
    /// <returns>The mediator builder for chaining.</returns>
    public static IMediatorBuilder AddSagas(this IMediatorBuilder builder, Action<SagaBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var services = builder.Services;
        services.TryAddSingleton(typeof(ISagaRepository<>), typeof(InMemorySagaRepository<>));

        // DI skips this open generic for events which do not satisfy its ISagaEvent constraint.
        services.TryAddEnumerable(ServiceDescriptor.Scoped(typeof(IEventHandler<>), typeof(SagaProcessor<>)));

        configure(new SagaBuilder(services));

        return builder;
    }
}
