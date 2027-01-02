namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Allocations")]
[NotInParallel]
public class TelemetryAllocationTests
{
    [Test]
    public async Task SendAsync_ActivityAndMetrics_AllocatesNoMoreThanAnEquivalentInterceptor(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        Skip.When(AllocationMeasure.IsDebugBuild, AllocationMeasure.DebugSkipReason);

        var reference = AllocationMeasure.MeasureSend(
            s => s.AddSingleton<IRequestInterceptor<AllocationMeasure.Command, string>, ReferenceTelemetry>(),
            cancellationToken
        );
        var builtIn = AllocationMeasure.MeasureSend(s => s.AddPulse(c => c.AddActivityAndMetrics()), cancellationToken);

        _ = await Assert.That(builtIn - reference).IsLessThanOrEqualTo(64L);
    }

    // Does the same telemetry work (activity, tags, counter, histogram) with a cached activity name and a TagList
    // copy. Comparing both keeps the test independent of the listeners of the host.
    private sealed class ReferenceTelemetry : IRequestInterceptor<AllocationMeasure.Command, string>
    {
        private static readonly ActivitySource Source = new("NetEvolve.Pulse");
        private static readonly Meter Meter = new("NetEvolve.Pulse");
        private static readonly Counter<long> Counter = Meter.CreateCounter<long>("reference.total");
        private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("reference.duration");

        public async Task<string> HandleAsync(
            AllocationMeasure.Command request,
            Func<AllocationMeasure.Command, CancellationToken, Task<string>> handler,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            var tags = new TagList
            {
                { "pulse.request.type", "Command" },
                { "pulse.request.name", nameof(AllocationMeasure.Command) },
                { "pulse.response.type", nameof(String) },
            };
            using var activity = Source.StartActivity(
                "Command.Command",
                ActivityKind.Internal,
                parentId: null,
                tags: tags
            );
            var start = TimeProvider.System.GetUtcNow();
            _ = activity
                ?.SetStartTime(start.UtcDateTime)
                .SetTag("pulse.request.correlation_id", request.CorrelationId)
                .SetTag("pulse.causation_id", request.CausationId)
                .SetTag("pulse.request.timestamp", start);
            Counter.Add(1, tags);

            var response = await handler(request, cancellationToken).ConfigureAwait(false);

            var end = TimeProvider.System.GetUtcNow();
            _ = activity
                ?.SetEndTime(end.UtcDateTime)
                .SetTag("pulse.response.timestamp", end)
                .SetTag("pulse.success", true);
            tags.Add("pulse.success", true);
            Duration.Record((end - start).TotalMilliseconds, tags);
            return response;
        }
    }
}
