namespace NetEvolve.Pulse.Internals;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse.Queues;
using RabbitMQ.Client;

/// <summary>
/// The capabilities of a queue on RabbitMQ.
/// </summary>
internal sealed class RabbitMqQueueOptions : QueueBrokerOptions
{
    protected override bool SupportsStrictOrder => true;

    // Depends on the version of the broker, which is verified when the queue is initialized.
    protected override bool SupportsDelay => true;

    protected override IQueueBroker CreateBroker(IServiceProvider services, string queueName) =>
        new RabbitMqQueueBroker(services.GetRequiredService<IConnection>(), queueName, StrictOrder, UseDelay);
}
