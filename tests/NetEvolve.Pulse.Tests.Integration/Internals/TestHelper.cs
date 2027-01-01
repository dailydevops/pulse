namespace NetEvolve.Pulse.Tests.Integration.Internals;

internal static class TestHelper
{
    internal static string TargetFramework
    {
        get
        {
#if NET11_0
            return "net11";
#elif NET10_0
            return "net10";
#endif
        }
    }
}
