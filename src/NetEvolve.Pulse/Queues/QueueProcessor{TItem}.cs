namespace NetEvolve.Pulse.Queues;

/// <summary>
/// Base class of the processing side of a queue. It owns the worker loop (delays, batching, retries and shutdown);
/// a subclass only decides which eligible item is next.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
public abstract class QueueProcessor<TItem>
{
    /// <summary>
    /// Selects the next item to process.
    /// </summary>
    /// <param name="items">The eligible items; never empty.</param>
    /// <returns>One of <paramref name="items"/>.</returns>
    /// <remarks>Called while the queue is locked: return quickly and do not enqueue from here.</remarks>
    protected internal abstract QueuedItem<TItem> SelectNext(EligibleItemCollection<TItem> items);

    // The queue has exactly one worker.
    internal async Task RunAsync(InMemoryQueue<TItem> queue, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var (batch, wake, changed, completed) = queue.TryTake(this);

                if (completed)
                {
                    return;
                }

                if (batch is null)
                {
                    await queue.WaitAsync(changed, wake, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await queue.ProcessAsync(batch, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The worker must survive a faulty custom SelectNext.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                await queue.BackOffAsync(ex, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
