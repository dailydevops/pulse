namespace NetEvolve.Pulse.Extensibility.Queues;

/// <summary>
/// Wraps every consume attempt of a queue. This pipeline is independent of the mediator interceptors.
/// </summary>
/// <typeparam name="TItem">The type of the queued items.</typeparam>
/// <remarks>
/// Register implementations in the service collection. The first registered interceptor is the outermost one.
/// </remarks>
public interface IQueueInterceptor<TItem>
{
    /// <summary>
    /// Handles one attempt.
    /// </summary>
    /// <param name="items">The items of this attempt; a single element for queues without batching.</param>
    /// <param name="handler">The next step of the pipeline.</param>
    /// <param name="cancellationToken">Canceled when the shutdown drain time is used up.</param>
    /// <returns>A task representing the operation.</returns>
    Task HandleAsync(
        IReadOnlyList<TItem> items,
        Func<IReadOnlyList<TItem>, CancellationToken, Task> handler,
        CancellationToken cancellationToken = default
    );
}
