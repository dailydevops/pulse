namespace NetEvolve.Pulse.Tests.Unit.Queues;

using NetEvolve.Pulse.Extensibility.Queues;

internal sealed class Consumer(Recorder recorder) : IQueueConsumer<Job>
{
    public Task ConsumeAsync(Job item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        recorder.Add($"{item.Id}");
        return recorder.OnConsume(item, cancellationToken);
    }
}
