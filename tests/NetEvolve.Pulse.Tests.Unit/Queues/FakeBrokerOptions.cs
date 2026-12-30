namespace NetEvolve.Pulse.Tests.Unit.Queues;

using NetEvolve.Pulse.Queues;

internal sealed class FakeBrokerOptions(FakeBroker broker) : QueueBrokerOptions
{
    public bool Delay { get; set; } = true;

    public bool Strict { get; set; } = true;

    protected internal override bool SupportsStrictOrder => Strict;

    protected internal override bool SupportsDelay => Delay;

    protected internal override IQueueBroker CreateBroker(IServiceProvider services, string queueName)
    {
        broker.QueueName = queueName;
        return broker;
    }
}
