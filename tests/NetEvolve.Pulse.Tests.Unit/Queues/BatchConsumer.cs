namespace NetEvolve.Pulse.Tests.Unit.Queues;

using NetEvolve.Pulse.Extensibility.Queues;

internal sealed class BatchConsumer(Recorder recorder) : IQueueBatchConsumer<Job>
{
    public async Task ConsumeAsync(IReadOnlyList<Job> items, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        recorder.Add(string.Join('+', items.Select(x => x.Id)));
        foreach (var item in items)
        {
            await recorder.OnConsume(item, cancellationToken);
        }
    }
}
