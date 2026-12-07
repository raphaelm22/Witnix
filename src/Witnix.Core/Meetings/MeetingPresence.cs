namespace Witnix.Core.Meetings;

/// Whether a meeting is going on, from what Windows shows every few seconds: the apps on the
/// microphone, whether a Teams meeting window is open, and whether Teams is playing sound.
/// The microphone alone misses meetings joined listen-only (a webinar, a town hall): Teams then
/// never opens it. A meeting window alone is also the pre-join screen; Teams' sound alone is
/// also a notification or a video in a chat. Together they are a call.
public sealed class MeetingPresence(TimeSpan soundMemory)
{
    public const string Teams = "Microsoft Teams";
    public static readonly TimeSpan DefaultSoundMemory = TimeSpan.FromSeconds(10);

    DateTime? lastSound;

    /// Started: the apps whose meeting has begun, for automatic recording: on the microphone,
    /// or Teams with a meeting window open and sound in the last seconds (people stop talking).
    /// InProgress: for the end of a meeting: on the microphone, or a Teams meeting window open.
    /// Silence never ends a meeting.
    public (IReadOnlySet<string> Started, IReadOnlySet<string> InProgress) Update(
        IReadOnlySet<string> appsUsingMic, bool teamsMeetingWindow, bool teamsSound, DateTime now)
    {
        if (teamsSound) lastSound = now;
        var heard = lastSound is { } t && now - t <= soundMemory;
        var started = new HashSet<string>(appsUsingMic, StringComparer.Ordinal);
        var inProgress = new HashSet<string>(appsUsingMic, StringComparer.Ordinal);
        if (teamsMeetingWindow)
        {
            inProgress.Add(Teams);
            if (heard) started.Add(Teams);
        }
        return (started, inProgress);
    }
}
