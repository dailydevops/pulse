namespace NetEvolve.Pulse;

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;

/// <summary>
/// Registration of queues, in process or on a message broker. There is one queue per item type.
/// </summary>
public static class QueueExtensions
{
    /// <summary>
    /// Adds the queue of <typeparamref name="TItem"/>, resolved as <see cref="IQueueHandler{TItem}"/>.
    /// Items are processed one at a time by <typeparamref name="TConsumer"/>. They are kept in process, or on a
    /// message broker if <see cref="QueueOptions{TItem}.UseBroker"/> is configured.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <typeparam name="TConsumer">The consumer, registered as scoped service.</typeparam>
    /// <param name="builder">The mediator builder.</param>
    /// <param name="configure">Configures the queue.</param>
    /// <returns>The builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">A queue for <typeparamref name="TItem"/> is already added.</exception>
    /// <exception cref="NotSupportedException">The configured broker does not support an option of the queue.</exception>
    public static IMediatorBuilder AddQueue<
        TItem,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TConsumer
    >(this IMediatorBuilder builder, Action<QueueOptions<TItem>>? configure = null)
        where TConsumer : class, IQueueConsumer<TItem>
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new QueueOptions<TItem>();
        configure?.Invoke(options);

        AddCore(builder.Services, options, static (provider, item, cancellationToken) =>
            provider.GetRequiredService<IQueueConsumer<TItem>>().ConsumeAsync(item, cancellationToken)
        );
        _ = builder.Services.AddScoped<IQueueConsumer<TItem>, TConsumer>();

        return builder;
    }

    /// <summary>
    /// Adds the queue of <typeparamref name="TItem"/> for an application that only enqueues. The items are consumed
    /// by another application, so the queue has to be on a message broker.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <param name="builder">The mediator builder.</param>
    /// <param name="configure">Configures the queue, including its broker.</param>
    /// <returns>The builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// No broker is configured, or a queue for <typeparamref name="TItem"/> is already added.
    /// </exception>
    /// <exception cref="NotSupportedException">The broker does not support an option of the queue.</exception>
    public static IMediatorBuilder AddQueue<TItem>(this IMediatorBuilder builder, Action<QueueOptions<TItem>> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new QueueOptions<TItem>();
        configure(options);

        if (options.Broker is null)
        {
            throw new InvalidOperationException(
                $"The queue of '{typeof(TItem)}' has no consumer, so it needs a message broker."
            );
        }

        AddCore(builder.Services, options, consume: null);

        return builder;
    }

    private static void AddCore<TItem>(
        IServiceCollection services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, TItem, CancellationToken, Task>? consume
    )
    {
        options.Validate();

        if (services.Any(x => x.ServiceType == typeof(IQueueHandler<TItem>)))
        {
            throw new InvalidOperationException($"A queue for '{typeof(TItem)}' is already registered.");
        }

        services.TryAddSingleton(TimeProvider.System);

        if (options.Broker is not null)
        {
            _ = services.AddSingleton(provider => new BrokerQueue<TItem>(provider, options, consume));
            _ = services.AddSingleton<IQueueHandler<TItem>>(x => x.GetRequiredService<BrokerQueue<TItem>>());
            _ = services.AddSingleton<IHostedService>(x => x.GetRequiredService<BrokerQueue<TItem>>());
            return;
        }

        // Only the producer overload has no consumer, and it requires a broker.
        _ = services.AddSingleton(provider =>
            options.IsFifo
                ? new ChannelQueue<TItem>(provider, options, consume!)
                : new InMemoryQueue<TItem>(provider, options, consume!)
        );
        _ = services.AddSingleton<IQueueHandler<TItem>>(x => x.GetRequiredService<InMemoryQueue<TItem>>());
        _ = services.AddSingleton<IHostedService>(x => x.GetRequiredService<InMemoryQueue<TItem>>());
    }
}
