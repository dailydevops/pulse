namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Allocations")]
[NotInParallel]
public class SendAllocationTests
{
    [Test]
    public async Task SendAsync_WithoutInterceptors_DoesNotAllocate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Skip.When(AllocationMeasure.IsDebugBuild, AllocationMeasure.DebugSkipReason);

        var bytes = AllocationMeasure.MeasureSend(_ => { }, cancellationToken);

        _ = await Assert.That(bytes).IsEqualTo(0L);
    }
}
