namespace NetEvolve.Pulse;

using Azure.Messaging.ServiceBus;
using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;

/// <summary>
/// Extension methods for queues on Azure Service Bus.
/// </summary>
public static class AzureServiceBusQueueExtensions
{
    /// <summary>
    /// Keeps the items of the queue on Azure Service Bus. Failed items move to the dead-letter subqueue.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <param name="options">The queue options.</param>
    /// <param name="configure">Configures the broker queue.</param>
    /// <returns>The queue options for chaining.</returns>
    /// <remarks>
    /// <para><c>ServiceBusClient</c> must be registered in the DI container.</para>
    /// <para>
    /// Pulse never creates, changes or reads the definition of a queue, so applications only need the Send or Listen
    /// claim. The queue has to exist before the application starts, and requires sessions if, and only if,
    /// <see cref="QueueBrokerOptions.StrictOrder"/> is set.
    /// </para>
    /// <para>
    /// An application with the Listen claim verifies both at startup. With the Send claim alone, a missing queue and
    /// a queue that requires sessions without <see cref="QueueBrokerOptions.StrictOrder"/> are only reported by the
    /// first enqueued item, and <see cref="QueueBrokerOptions.StrictOrder"/> on a queue without sessions is not
    /// detected.
    /// </para>
    /// </remarks>
    public static QueueOptions<TItem> UseAzureServiceBus<TItem>(
        this QueueOptions<TItem> options,
        Action<QueueBrokerOptions>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(options);

        var broker = new AzureServiceBusQueueOptions();
        configure?.Invoke(broker);

        return options.UseBroker(broker);
    }
}
