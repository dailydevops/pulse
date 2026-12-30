namespace NetEvolve.Pulse.Sagas;

using System.Runtime.ExceptionServices;
using NetEvolve.Pulse.Extensibility;

/// <summary>
/// The saga execution engine: passes an event to every registered saga which handles it.
/// </summary>
internal sealed class SagaProcessor<TEvent>(
    IEnumerable<SagaRegistration> registrations,
    IServiceProvider serviceProvider
) : IPostEventHandler<TEvent>
    where TEvent : ISagaEvent
{
    public bool IsApplicable => registrations.Any(r => r.Handles<TEvent>(serviceProvider));

    public async Task HandleAsync(TEvent message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var exceptions = new List<Exception>();

        foreach (var registration in registrations)
        {
            if (!registration.Handles<TEvent>(serviceProvider))
            {
                continue;
            }

            try
            {
                await registration.ProcessAsync(serviceProvider, message, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                exceptions.Add(ex);
            }
        }

        if (exceptions.Count > 1)
        {
            throw new AggregateException("One or more sagas failed.", exceptions);
        }

        // A single failure is rethrown unwrapped, with its original stack trace.
        var single = exceptions.Count == 1 ? ExceptionDispatchInfo.Capture(exceptions[0]) : null;
        single?.Throw();
    }
}
