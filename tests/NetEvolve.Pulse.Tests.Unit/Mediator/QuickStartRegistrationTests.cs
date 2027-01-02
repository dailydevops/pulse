namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Mediator")]
public class QuickStartRegistrationTests
{
    // README "Quick Start": AddPulse without AddLogging.
    [Test]
    public async Task AddPulse_WithoutLogging_ResolvesMediatorAndPublishes(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddPulse();
        _ = services.AddSingleton<IEventHandler<Notice>, FailingHandler>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // A failing handler makes the mediator write to its logger
        _ = await Assert
            .That(() => mediator.PublishAsync(new Notice(), cancellationToken))
            .Throws<AggregateException>();
    }

    private sealed class Notice : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = "1";
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class FailingHandler : IEventHandler<Notice>
    {
        public Task HandleAsync(Notice message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("failed");
        }
    }
}
