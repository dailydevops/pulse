namespace NetEvolve.Pulse.Internals;

using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse.Queues;

/// <summary>
/// The capabilities of a queue on Azure Service Bus.
/// </summary>
internal sealed class AzureServiceBusQueueOptions : QueueBrokerOptions
{
    protected override bool SupportsStrictOrder => true;

    protected override bool SupportsDelay => true;

    protected override IQueueBroker CreateBroker(IServiceProvider services, string queueName) =>
        new AzureServiceBusQueueBroker(
            services.GetRequiredService<ServiceBusClient>(),
            queueName,
            StrictOrder,
            services.GetRequiredService<TimeProvider>()
        );
}
