namespace Witnix.Host;

/// How long an automatic recording waits for the meeting app to take the microphone first.
/// Ready when the app has it, or when the limit has passed (a listen-only meeting never takes it).
public sealed class MeetingMicWait(TimeSpan limit)
{
    public static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(20);

    DateTime? since;

    public bool Ready(bool appOnMicrophone, DateTime now)
    {
        if (appOnMicrophone) return true;
        since ??= now;
        return now - since >= limit;
    }
}
