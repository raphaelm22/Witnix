namespace Witnix.Core.Meetings;

/// Whether a meeting is going on, from what Windows shows every few seconds: the apps on the
/// microphone, whether a Teams meeting window is open, and Teams' audio: whether it has a call
/// stream open at all, and whether that stream is making sound.
/// The microphone alone misses meetings joined listen-only (a webinar, a town hall): Teams then
/// never opens it. A meeting window alone is also the pre-join screen, and the window Teams
/// leaves open after a call; Teams' sound alone is also a notification or a video in a chat.
/// Together they are a call.
public sealed class MeetingPresence(TimeSpan soundMemory)
{
    public const string Teams = "Microsoft Teams";
    public static readonly TimeSpan DefaultSoundMemory = TimeSpan.FromSeconds(10);

    DateTime? lastSound, lastStream;

    /// Started: the apps whose meeting has begun, for automatic recording: on the microphone,
    /// or Teams with a meeting window open and sound in the last seconds (people stop talking).
    /// InProgress: for the end of a meeting: on the microphone, or Teams with a meeting window
    /// open and its call stream open in the last seconds. Silence does not end a meeting (the
    /// stream stays open while nobody talks); leaving it does (the stream closes, even when
    /// the window stays). teamsStream is null when it could not be read: no data is no end.
    public (IReadOnlySet<string> Started, IReadOnlySet<string> InProgress) Update(
        IReadOnlySet<string> appsUsingMic, bool teamsMeetingWindow, bool teamsSound, bool? teamsStream, DateTime now)
    {
        if (teamsSound) lastSound = now;
        if (teamsStream != false) lastStream = now;
        bool Recent(DateTime? t) => t is { } at && now - at <= soundMemory;
        var started = new HashSet<string>(appsUsingMic, StringComparer.Ordinal);
        var inProgress = new HashSet<string>(appsUsingMic, StringComparer.Ordinal);
        if (teamsMeetingWindow)
        {
            if (Recent(lastStream)) inProgress.Add(Teams);
            if (Recent(lastSound)) started.Add(Teams);
        }
        return (started, inProgress);
    }
}
