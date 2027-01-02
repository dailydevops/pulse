namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Allocations")]
[NotInParallel]
public class PublishAllocationTests
{
    [Test]
    public async Task PublishAsync_SingleHandler_MediatorOverheadStaysSmall(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Skip.When(AllocationMeasure.IsDebugBuild, AllocationMeasure.DebugSkipReason);

        await using var provider = AllocationMeasure.Build(s =>
            s.AddSingleton<IEventHandler<AllocationMeasure.Notice>, AllocationMeasure.NoticeHandler>()
        );
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        var mediator = services.GetRequiredService<IMediator>();
        var dispatcher = new ParallelEventDispatcher();
        var notice = new AllocationMeasure.Notice();
        Func<IEventHandler<AllocationMeasure.Notice>, AllocationMeasure.Notice, CancellationToken, Task> invoker =
            static (h, m, t) => h.HandleAsync(m, t);

        var baseline = AllocationMeasure.Measure(() =>
            dispatcher.DispatchAsync(
                notice,
                (IEventHandler<AllocationMeasure.Notice>[])
                    services.GetServices<IEventHandler<AllocationMeasure.Notice>>(),
                invoker,
                cancellationToken
            )
        );
        var publish = AllocationMeasure.Measure(() => mediator.PublishAsync(notice, cancellationToken));

        _ = await Assert.That(publish - baseline).IsLessThanOrEqualTo(128L);
    }
}
