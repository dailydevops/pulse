namespace NetEvolve.Pulse.Tests.Unit.Queues;

using NetEvolve.Pulse.Queues;

/// <summary>
/// FIFO order through a custom processor, which keeps the queue on the sorted store.
/// </summary>
internal sealed class OldestFirstProcessor : QueueProcessor<Job>
{
    protected internal override QueuedItem<Job> SelectNext(EligibleItemCollection<Job> items) => items.Oldest;
}
