using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Meetings;

namespace Witnix.Host;

/// What the meeting app says, and what the microphone's decisions are carried out with.
/// Source and Held are null for a recording whose microphone is opened as chosen (only the
/// meeting's mute applies to it).
sealed record MeetingMicrophoneParts(
    SwitchedSource? Source,
    Func<IReadOnlyList<string>?>? Held,
    Func<string?> DefaultDevice,
    Func<string, ICaptureSource> Open,
    Func<IReadOnlySet<nint>, MuteButton?> ReadMuteButton,
    Func<DateTime> UtcNow);

/// The microphone of one recording against the meeting's: opened only while the app holds it,
/// silent while the call is muted there, and on whatever they say when the user turns it on.
sealed class MeetingMicrophone(MeetingMicrophoneParts parts, Action<bool> silence, Action changed, bool userMuted) : IAsyncDisposable
{
    static readonly TimeSpan RetryOpening = TimeSpan.FromSeconds(2);

    readonly Lock state = new();
    readonly MeetingMicRule rule = new(MeetingMicRule.DefaultHold, MeetingMicRule.DefaultAgain);
    readonly MeetingMute mute = new(MeetingMute.DefaultHold);
    bool user = userMuted, overridden;
    bool? inMeeting;
    string? wanted, opened;
    DateTime failedAt;
    MuteButton? logged;
    int ticks, ticking;
    volatile VoiceOff voice = parts.Source is null ? VoiceOff.None : VoiceOff.NoMeetingMicrophone;
    volatile IReadOnlySet<nint> callWindows = new HashSet<nint>();
    Timer? timer;

    /// Why the voice is not being recorded, the user's own mute aside.
    public VoiceOff Voice => user ? VoiceOff.None : voice;

    /// The Teams call windows now, where the mute button is.
    public IReadOnlySet<nint> CallWindows { set => callWindows = value; }

    public void Start(TimeSpan period)
    {
        Apply();
        if (period != Timeout.InfiniteTimeSpan) timer = new Timer(HostLog.Guarded("meeting microphone", Tick), null, period, period);
    }

    bool Withheld => inMeeting == true || parts.Source is not null && wanted is null;

    /// The user's own button. On while the meeting withholds the voice, it stays on against the
    /// meeting until turned off or the recording ends.
    public void SetUserMuted(bool muted)
    {
        lock (state)
        {
            overridden = !muted && (overridden || Withheld);
            user = muted;
            Apply();
        }
    }

    /// Every 250 ms while recording.
    public void Tick()
    {
        if (Interlocked.Exchange(ref ticking, 1) == 1) return;
        try
        {
            var now = parts.UtcNow();
            if (parts.Source is { } source) Follow(source, now);
            var button = parts.ReadMuteButton(callWindows);
            if (button is not null && button != logged)
            {
                logged = button;
                HostLog.Write($"meeting microphone button: {button}");
            }
            var before = Voice;
            lock (state)
            {
                inMeeting = mute.Update(button is { } read ? MeetingMute.Muted(read) : null, now);
                Apply();
            }
            if (Voice != before) changed();
        }
        finally
        {
            Volatile.Write(ref ticking, 0);
        }
    }

    void Follow(SwitchedSource source, DateTime now)
    {
        // asking who holds the microphone walks every process and session: every other tick
        if (ticks++ % 2 == 0)
        {
            var held = rule.Update(parts.Held!(), now);
            bool on;
            lock (state) on = overridden;
            var want = held ?? (on ? opened ?? parts.DefaultDevice() : null);
            lock (state) wanted = want;
        }
        if (wanted != opened && (wanted is null || now - failedAt >= RetryOpening))
        {
            if (wanted is not { } device)
            {
                source.Close();
                opened = null;
                HostLog.Write("meeting microphone closed: the meeting app let go of it");
            }
            else if (source.Open(() => parts.Open(device)))
            {
                opened = device;
                HostLog.Write($"meeting microphone opened: {source.Name}");
            }
            else (opened, failedAt) = (null, now);
        }
        source.Tick();
    }

    // with `state` held, but for the first one
    void Apply()
    {
        voice = overridden ? VoiceOff.None
            : parts.Source is not null && wanted is null ? VoiceOff.NoMeetingMicrophone
            : inMeeting == true ? VoiceOff.MutedInMeeting : VoiceOff.None;
        silence(user || !overridden && inMeeting == true);
    }

    public ValueTask DisposeAsync() => timer?.DisposeAsync() ?? default;
}
