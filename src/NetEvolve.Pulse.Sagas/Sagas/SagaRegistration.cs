namespace NetEvolve.Pulse.Sagas;

using Microsoft.Extensions.DependencyInjection;

internal abstract class SagaRegistration
{
    public abstract Type SagaType { get; }

    public abstract Type StateType { get; }

    public abstract bool Handles<TEvent>(IServiceProvider serviceProvider)
        where TEvent : ISagaEvent;

    public abstract Task ProcessAsync<TEvent>(
        IServiceProvider serviceProvider,
        TEvent message,
        CancellationToken cancellationToken
    )
        where TEvent : ISagaEvent;
}
