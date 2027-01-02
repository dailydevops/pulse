namespace NetEvolve.Pulse.Dispatchers;

using NetEvolve.Pulse.Extensibility;

/// <summary>
/// Event dispatcher that executes handlers sequentially in registration order.
/// Suitable when handler execution order matters or handlers access shared state.
/// </summary>
/// <remarks>
/// <para><strong>Execution Behavior:</strong></para>
/// Handlers execute one at a time in the order they were registered in the DI container.
/// Each handler completes before the next one starts.
/// The outbox handler registered by <c>AddOutbox()</c> is never passed to this dispatcher: the mediator
/// always runs it first and on its own, so registration order applies only to the remaining handlers.
/// <para><strong>Error Handling:</strong></para>
/// Individual handler failures do not prevent subsequent handlers from executing.
/// All handlers are executed regardless of failures. If any handlers fail, an
/// <see cref="AggregateException"/> is thrown after all handlers have completed,
/// containing all exceptions that occurred.
/// <para><strong>Use Cases:</strong></para>
/// <list type="bullet">
/// <item><description>Handlers with ordering dependencies</description></item>
/// <item><description>Handlers accessing shared mutable state</description></item>
/// <item><description>Debugging and troubleshooting event flows</description></item>
/// <item><description>Rate-sensitive downstream systems</description></item>
/// </list>
/// <para><strong>⚠️ Performance Consideration:</strong></para>
/// Sequential execution may significantly impact throughput for high-volume event processing.
/// Consider <see cref="ParallelEventDispatcher"/> when order independence is guaranteed.
/// </remarks>
/// <example>
/// <code>
/// // Register sequential dispatcher
/// services.AddPulse(config =>
/// {
///     config.UseDefaultEventDispatcher&lt;SequentialEventDispatcher&gt;();
/// });
/// </code>
/// </example>
/// <seealso cref="IEventDispatcher"/>
/// <seealso cref="ParallelEventDispatcher"/>
public sealed class SequentialEventDispatcher : IEventDispatcher
{
    /// <inheritdoc />
    /// <remarks>
    /// Iterates through handlers sequentially, awaiting each handler before proceeding to the next.
    /// Respects cancellation between handler invocations.
    /// Exceptions from individual handlers are collected and thrown as an <see cref="AggregateException"/>
    /// after all handlers have completed.
    /// </remarks>
    public async Task DispatchAsync<TEvent>(
        TEvent message,
        IEnumerable<IEventHandler<TEvent>> handlers,
        Func<IEventHandler<TEvent>, TEvent, CancellationToken, Task> invoker,
        CancellationToken cancellationToken
    )
        where TEvent : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(handlers);
        ArgumentNullException.ThrowIfNull(invoker);

        // Arrays are indexed: enumerating them through the interface allocates an enumerator
        var array = handlers as IEventHandler<TEvent>[];
        using var enumerator = array is null ? handlers.GetEnumerator() : null;
        List<Exception>? exceptions = null;

        for (var i = 0; enumerator?.MoveNext() ?? i < array!.Length; i++)
        {
            var handler = enumerator is null ? array![i] : enumerator.Current;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await invoker(handler, message, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                (exceptions ??= []).Add(ex);
            }
        }

        if (exceptions is not null)
        {
            throw new AggregateException("One or more event handlers failed.", exceptions);
        }
    }
}
