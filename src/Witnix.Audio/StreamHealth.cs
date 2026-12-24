namespace Witnix.Audio;

/// When a capture stream counts as stopped, and when to try to open it again. A microphone
/// delivers packets all the time, so their absence means it stopped; a loopback delivers none
/// while nothing plays, so for it only the stream ending does.
public sealed class StreamHealth(bool loopback, Func<TimeSpan> now)
{
    static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(3);
    static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(2);

    long lastPacket = now().Ticks;
    TimeSpan? lastAttempt;
    volatile bool ended, opening;

    /// Since the last packet (or since the stream was opened).
    public TimeSpan Quiet => now() - TimeSpan.FromTicks(Interlocked.Read(ref lastPacket));

    public bool Stalled => ended || !loopback && Quiet > StallAfter;

    public void Packet() => Interlocked.Exchange(ref lastPacket, now().Ticks);

    /// The stream ended by itself, or could not be opened.
    public void Ended()
    {
        ended = true;
        opening = false;
    }

    /// A stream is about to be opened: it is not opened again until that is over.
    public void Opening()
    {
        ended = false;
        opening = true;
        Packet();
    }

    /// It opened: it is given time to deliver, however long the opening took.
    public void Opened()
    {
        Packet();
        opening = false;
    }

    /// True when the stream is to be opened again now; at most once every couple of seconds.
    public bool TakeReopen()
    {
        if (opening || !Stalled || now() - lastAttempt < RetryEvery) return false;
        lastAttempt = now();
        return true;
    }
}

/// Silence for a gap, in blocks: a long gap as one array would take gigabytes.
public static class Silence
{
    /// Blocks of at most one second.
    public static void Emit(long frames, int sampleRate, Action<float[]> emit)
    {
        for (; frames > 0; frames -= sampleRate) emit(new float[Math.Min(frames, sampleRate)]);
    }
}
