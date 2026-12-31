namespace NetEvolve.Pulse;

using Azure.Storage.Queues;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;

/// <summary>
/// Options of a queue on Azure Queue Storage.
/// </summary>
public sealed class AzureQueueStorageQueueOptions : QueueBrokerOptions
{
    internal AzureQueueStorageQueueOptions() { }

    /// <summary>
    /// Gets or sets how often an item is delivered at most. An item that comes back more often moves to the
    /// dead-letter queue without calling the consumer. Every delivery counts, also one that is returned on shutdown.
    /// Default: 10.
    /// </summary>
    public int MaxDeliveryCount { get; set; } = 10;

    /// <inheritdoc />
    protected override bool SupportsStrictOrder => false;

    /// <inheritdoc />
    protected override bool SupportsDelay => true;

    /// <inheritdoc />
    protected override IQueueBroker CreateBroker(IServiceProvider services, string queueName) =>
        new AzureQueueStorageQueueBroker(
            services.GetRequiredService<QueueServiceClient>(),
            queueName,
            MaxDeliveryCount,
            services.GetRequiredService<ILogger<AzureQueueStorageQueueBroker>>(),
            services.GetRequiredService<TimeProvider>()
        );
}
