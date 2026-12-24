using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Witnix.Audio;

/// Time the computer has been awake. A recording is timed by it: what it was suspended for is
/// not audio that went missing, and must not come back as hours of silence.
public static class AwakeClock
{
    /// Since an arbitrary moment: only differences mean something.
    public static TimeSpan Now =>
        // on Windows Stopwatch goes on counting while suspended; on macOS it stops by itself
        OperatingSystem.IsWindows() && QueryUnbiasedInterruptTime(out var ticks) ? TimeSpan.FromTicks((long)ticks) : Stopwatch.GetElapsedTime(0);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);
}

/// Tells that the computer was suspended: the wall clock went on and the awake one did not.
public sealed class SuspendDetector
{
    static readonly TimeSpan Threshold = TimeSpan.FromSeconds(5);

    readonly Func<DateTime> utcNow;
    readonly Func<TimeSpan> awake;
    DateTime lastWall;
    TimeSpan lastAwake;

    public SuspendDetector(Func<DateTime> utcNow, Func<TimeSpan> awake)
    {
        this.utcNow = utcNow;
        this.awake = awake;
        (lastWall, lastAwake) = (utcNow(), awake());
    }

    /// How long the computer was suspended since the last call; zero when it was not.
    public TimeSpan Check()
    {
        var (wall, up) = (utcNow(), awake());
        var slept = wall - lastWall - (up - lastAwake);
        (lastWall, lastAwake) = (wall, up);
        return slept > Threshold ? slept : TimeSpan.Zero;
    }
}
