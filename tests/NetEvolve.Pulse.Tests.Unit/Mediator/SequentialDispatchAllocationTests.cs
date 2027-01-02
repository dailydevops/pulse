namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Allocations")]
[NotInParallel]
public class SequentialDispatchAllocationTests
{
    [Test]
    public async Task SequentialDispatch_AllHandlersSucceed_DoesNotAllocate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Skip.When(AllocationMeasure.IsDebugBuild, AllocationMeasure.DebugSkipReason);

        var dispatcher = new SequentialEventDispatcher();
        var notice = new AllocationMeasure.Notice();
        IEventHandler<AllocationMeasure.Notice>[] handlers = [new AllocationMeasure.NoticeHandler()];
        Func<IEventHandler<AllocationMeasure.Notice>, AllocationMeasure.Notice, CancellationToken, Task> invoker =
            static (h, m, t) => h.HandleAsync(m, t);

        var bytes = AllocationMeasure.Measure(() =>
            dispatcher.DispatchAsync(notice, handlers, invoker, cancellationToken)
        );

        _ = await Assert.That(bytes).IsEqualTo(0L);
    }
}
