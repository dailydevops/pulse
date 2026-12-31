namespace NetEvolve.Pulse;

using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;
using RabbitMQ.Client;

/// <summary>
/// Extension methods for queues on RabbitMQ.
/// </summary>
public static class RabbitMqQueueExtensions
{
    /// <summary>
    /// Keeps the items of the queue on RabbitMQ, as a durable quorum queue with the dead-letter queue
    /// <c>{queue name}.dead-letter</c>. Both queues are declared at startup.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <param name="options">The queue options.</param>
    /// <param name="configure">Configures the broker queue.</param>
    /// <returns>The queue options for chaining.</returns>
    /// <remarks>
    /// <para><c>IConnection</c> must be registered in the DI container.</para>
    /// <para>
    /// <see cref="QueueBrokerOptions.UseDelay"/> requires RabbitMQ 4.4 or later, which is verified at startup.
    /// All applications that use the queue must agree on <see cref="QueueBrokerOptions.StrictOrder"/>.
    /// </para>
    /// </remarks>
    public static QueueOptions<TItem> UseRabbitMq<TItem>(
        this QueueOptions<TItem> options,
        Action<QueueBrokerOptions>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(options);

        var broker = new RabbitMqQueueOptions();
        configure?.Invoke(broker);

        return options.UseBroker(broker);
    }
}
