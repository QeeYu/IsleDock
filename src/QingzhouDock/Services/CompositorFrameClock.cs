using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QingzhouDock.Services;

internal static class CompositorFrameClock
{
    private static readonly TimeSpan FallbackInterval = TimeSpan.FromMilliseconds(16);

    internal static Task WaitAsync()
    {
        var started = Stopwatch.GetTimestamp();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
            DCompositionWaitForCompositorClock(0, 0, 40) == 0)
            return Task.CompletedTask;

        var remaining = FallbackInterval - Stopwatch.GetElapsedTime(started);
        return remaining > TimeSpan.Zero ? Task.Delay(remaining) : Task.CompletedTask;
    }

    [DllImport("dcomp.dll", ExactSpelling = true)]
    private static extern uint DCompositionWaitForCompositorClock(uint count, nint handles, uint timeoutInMs);
}
