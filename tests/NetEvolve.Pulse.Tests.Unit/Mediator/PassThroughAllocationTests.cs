namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Allocations")]
[NotInParallel]
public class PassThroughAllocationTests
{
    [Test]
    public async Task SendAsync_TimeoutInterceptorPassThrough_CostsNoMoreThanAPlainPassThrough(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        Skip.When(AllocationMeasure.IsDebugBuild, AllocationMeasure.DebugSkipReason);

        var plain = AllocationMeasure.MeasureSend(
            s => s.AddSingleton<IRequestInterceptor<AllocationMeasure.Command, string>, Plain>(),
            cancellationToken
        );
        var builtIn = AllocationMeasure.MeasureSend(s => s.AddPulse(c => c.AddRequestTimeout()), cancellationToken);

        _ = await Assert.That(builtIn).IsLessThanOrEqualTo(plain);
    }

    private sealed class Plain : IRequestInterceptor<AllocationMeasure.Command, string>
    {
        public Task<string> HandleAsync(
            AllocationMeasure.Command request,
            Func<AllocationMeasure.Command, CancellationToken, Task<string>> handler,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            return handler(request, cancellationToken);
        }
    }
}
