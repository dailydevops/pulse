namespace NetEvolve.Pulse.Tests.Unit.Internals;

using System;

internal static class Allocations
{
    private const int Iterations = 1000;

    /// <summary>Bytes allocated on the current thread per call, after a warm-up.</summary>
    public static long PerCall(Action action)
    {
        for (var i = 0; i < Iterations; i++)
        {
            action();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Iterations; i++)
        {
            action();
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / Iterations;
    }
}
