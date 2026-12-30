namespace NetEvolve.Pulse.Tests.Unit.Queues;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Queues;

internal sealed class TestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private TestHost(ServiceProvider provider) => _provider = provider;

    public IServiceProvider Services => _provider;

    public ObservableTimeProvider Time => (ObservableTimeProvider)_provider.GetRequiredService<TimeProvider>();

    public Recorder Recorder => _provider.GetRequiredService<Recorder>();

    public CapturingLog Log => _provider.GetRequiredService<CapturingLog>();

    public Task EnqueueDelayedAsync(int id, TimeSpan delay, CancellationToken cancellationToken) =>
        Queue.EnqueueAsync(new Job(id), new QueueEnqueueOptions { Delay = delay }, cancellationToken);

    public IQueueHandler<Job> Queue => _provider.GetRequiredService<IQueueHandler<Job>>();

    public static TestHost Create(Action<IMediatorBuilder> configure)
    {
        var services = new ServiceCollection();
        _ = services
            .AddSingleton<CapturingLog>()
            .AddSingleton<ILoggerProvider>(p => p.GetRequiredService<CapturingLog>())
            .AddLogging()
            .AddSingleton<TimeProvider>(_ => new ObservableTimeProvider())
            .AddSingleton<Recorder>()
            .AddPulse(configure);
        return new TestHost(services.BuildServiceProvider(validateScopes: true));
    }

    public async Task EnqueueAsync(int[] ids, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var id in ids)
        {
            await Queue.EnqueueAsync(new Job(id), cancellationToken: cancellationToken);
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var service in _provider.GetServices<IHostedService>())
        {
            await service.StartAsync(cancellationToken);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var service in _provider.GetServices<IHostedService>())
        {
            await service.StopAsync(cancellationToken);
        }
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
