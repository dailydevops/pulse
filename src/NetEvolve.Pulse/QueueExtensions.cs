namespace NetEvolve.Pulse;

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Queues;

/// <summary>
/// Registration of in-process queues. There is one queue per item type.
/// </summary>
public static class QueueExtensions
{
    /// <summary>
    /// Adds the in-process queue of <typeparamref name="TItem"/>, resolved as <see cref="IQueueHandler{TItem}"/>.
    /// Items are processed one at a time by <typeparamref name="TConsumer"/>.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <typeparam name="TConsumer">The consumer, registered as scoped service.</typeparam>
    /// <param name="builder">The mediator builder.</param>
    /// <param name="configure">Configures the queue.</param>
    /// <returns>The builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">A queue for <typeparamref name="TItem"/> is already added.</exception>
    public static IMediatorBuilder AddQueue<
        TItem,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TConsumer
    >(this IMediatorBuilder builder, Action<QueueOptions<TItem>>? configure = null)
        where TConsumer : class, IQueueConsumer<TItem>
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new QueueOptions<TItem>();
        configure?.Invoke(options);

        AddCore(builder.Services, options, static async (provider, items, cancellationToken) =>
        {
            var consumer = provider.GetRequiredService<IQueueConsumer<TItem>>();
            foreach (var item in items)
            {
                await consumer.ConsumeAsync(item, cancellationToken).ConfigureAwait(false);
            }
        });
        _ = builder.Services.AddScoped<IQueueConsumer<TItem>, TConsumer>();

        return builder;
    }

    /// <summary>
    /// Adds the batched in-process queue of <typeparamref name="TItem"/>, resolved as
    /// <see cref="IQueueHandler{TItem}"/>.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <typeparam name="TConsumer">The consumer, registered as scoped service.</typeparam>
    /// <param name="builder">The mediator builder.</param>
    /// <param name="configure">Configures the queue.</param>
    /// <returns>The builder for chaining.</returns>
    /// <exception cref="InvalidOperationException">A queue for <typeparamref name="TItem"/> is already added.</exception>
    public static IMediatorBuilder AddBatchQueue<
        TItem,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TConsumer
    >(this IMediatorBuilder builder, Action<BatchQueueOptions<TItem>>? configure = null)
        where TConsumer : class, IQueueBatchConsumer<TItem>
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new BatchQueueOptions<TItem>();
        configure?.Invoke(options);

        AddCore(builder.Services, options, static (provider, items, cancellationToken) =>
            provider.GetRequiredService<IQueueBatchConsumer<TItem>>().ConsumeAsync(items, cancellationToken)
        );
        _ = builder.Services.AddScoped<IQueueBatchConsumer<TItem>, TConsumer>();

        return builder;
    }

    private static void AddCore<TItem>(
        IServiceCollection services,
        QueueOptions<TItem> options,
        Func<IServiceProvider, IReadOnlyList<TItem>, CancellationToken, Task> consume
    )
    {
        options.Validate();

        if (services.Any(x => x.ServiceType == typeof(IQueueHandler<TItem>)))
        {
            throw new InvalidOperationException($"A queue for '{typeof(TItem)}' is already registered.");
        }

        services.TryAddSingleton(TimeProvider.System);
        _ = services.AddSingleton(provider =>
            options.IsPlainFifo
                ? new ChannelQueue<TItem>(provider, options, consume)
                : new InMemoryQueue<TItem>(provider, options, consume)
        );
        _ = services.AddSingleton<IQueueHandler<TItem>>(x => x.GetRequiredService<InMemoryQueue<TItem>>());
        _ = services.AddSingleton<IHostedService>(x => x.GetRequiredService<InMemoryQueue<TItem>>());
    }
}
