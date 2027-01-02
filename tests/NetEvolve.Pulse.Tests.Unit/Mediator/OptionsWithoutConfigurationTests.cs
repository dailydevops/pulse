namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Caching;
using NetEvolve.Pulse.Interceptors;
using NetEvolve.Pulse.Outbox;
using TUnit.Core;

// A plain ServiceCollection has no IConfiguration; the options classes must then keep their defaults.
[TestGroup("Mediator")]
public class OptionsWithoutConfigurationTests
{
    [Test]
    public async Task AddRequestTimeout_WithoutConfiguration_ResolvesOptions() =>
        await ResolvesAsync<TimeoutRequestInterceptorOptions>(c => c.AddRequestTimeout());

    [Test]
    public async Task AddQueryCaching_WithoutConfiguration_ResolvesOptions() =>
        await ResolvesAsync<QueryCachingOptions>(c => c.AddQueryCaching());

    [Test]
    public async Task AddLogging_WithoutConfiguration_ResolvesOptions() =>
        await ResolvesAsync<LoggingInterceptorOptions>(c => c.AddLogging());

    [Test]
    public async Task AddOutbox_WithoutConfiguration_ResolvesOptions()
    {
        await ResolvesAsync<OutboxOptions>(c => c.AddOutbox());
        await ResolvesAsync<OutboxProcessorOptions>(c => c.AddOutbox());
    }

    private static async Task ResolvesAsync<TOptions>(Action<IMediatorBuilder> configure)
        where TOptions : class
    {
        var services = new ServiceCollection();
        _ = services.AddPulse(configure);
        await using var provider = services.BuildServiceProvider();

        _ = await Assert.That(() => provider.GetRequiredService<IOptions<TOptions>>().Value).ThrowsNothing();
    }
}
