namespace NetEvolve.Pulse.Internals;

using Azure.Storage.Queues;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse.Queues;

/// <summary>
/// The capabilities of a queue on Azure Queue Storage.
/// </summary>
internal sealed class AzureQueueStorageQueueOptions : QueueBrokerOptions
{
    protected override bool SupportsStrictOrder => false;

    protected override bool SupportsDelay => true;

    protected override IQueueBroker CreateBroker(IServiceProvider services, string queueName) =>
        new AzureQueueStorageQueueBroker(
            services.GetRequiredService<QueueServiceClient>(),
            queueName,
            services.GetRequiredService<TimeProvider>()
        );
}
