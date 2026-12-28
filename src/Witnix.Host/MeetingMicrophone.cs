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
    bool pending; // the app holds a microphone, not yet for long enough: nothing is withheld
    volatile bool left;
    bool? inMeeting;
    string? wanted, opened;
    DateTime failedAt;
    MuteButton? logged;
    readonly MicrophoneSound sound = new();
    int ticks, reading;
    TaskCompletionSource? following; // the look at the device under way
    volatile VoiceOff voice = parts.Source is null ? VoiceOff.None : VoiceOff.NoMeetingMicrophone;
    volatile IReadOnlySet<nint> callWindows = new HashSet<nint>();
    Timer? timer;

    /// The microphone opened by the meeting's rule; null for one opened as chosen.
    internal SwitchedSource? Source => parts.Source;

    /// Why the voice is not being recorded, the user's own mute aside.
    public VoiceOff Voice => user ? VoiceOff.None : voice;

    /// The Teams call windows now, where the mute button is.
    public IReadOnlySet<nint> CallWindows { set => callWindows = value; }

    /// How long a stop waits for the tick under way.
    public TimeSpan LeaveLimit { get; set; } = TimeSpan.FromSeconds(1);

    public void Start(TimeSpan period)
    {
        // asked at once: the first state already knows whether the app holds one
        if (parts.Source is not null)
        {
            try
            {
                rule.Update(parts.Held!(), parts.UtcNow());
                pending = rule.Waiting;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                HostLog.Write("asking for the meeting app's microphones failed: " + e.Message);
            }
        }
        Apply();
        if (period != Timeout.InfiniteTimeSpan) timer = new Timer(HostLog.Guarded("meeting microphone", Tick), null, period, period);
    }

    bool NoMicrophone => parts.Source is not null && wanted is null && !pending;

    bool Withheld => inMeeting == true || NoMicrophone;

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

    /// Every 250 ms while recording. The device and the mute button are looked after apart: a
    /// call that hangs in one (a slow opening, a frozen Teams) is skipped by the ticks after,
    /// which go on with the other.
    public void Tick()
    {
        var now = parts.UtcNow();
        try
        {
            if (parts.Source is { } source) LookAfterDevice(source, now);
        }
        finally
        {
            ReadMute(now);
        }
    }

    void LookAfterDevice(SwitchedSource source, DateTime now)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref following, done, null) is not null) return;
        try
        {
            if (!left) Changing(() => Follow(source, now));
        }
        finally
        {
            following = null;
            done.SetResult();
        }
    }

    void ReadMute(DateTime now)
    {
        if (Interlocked.Exchange(ref reading, 1) == 1)
        {
            Changing(() => Heard(null, now)); // a read that hangs: the last answer expires
            return;
        }
        try
        {
            MuteButton? button = null;
            try
            {
                button = parts.ReadMuteButton(callWindows);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // unknown, which lets the last answer expire
                HostLog.Write($"reading the mute button failed: {e.GetType().Name}: {e.Message}");
            }
            if (button is not null && button != logged)
            {
                logged = button;
                HostLog.Write($"meeting microphone button: {button}");
            }
            Changing(() => Heard(button, now));
        }
        finally
        {
            if (left) Release();
            Volatile.Write(ref reading, 0);
        }
    }

    void Heard(MuteButton? button, DateTime now)
    {
        lock (state) inMeeting = mute.Update(button is { } read ? MeetingMute.Muted(read) : null, now);
    }

    // applies what the step learnt and tells when the voice changed; nothing after the recording left
    void Changing(Action step)
    {
        var before = Voice;
        step();
        lock (state)
        {
            if (left) return;
            Apply();
        }
        if (Voice != before) changed();
    }

    // the call windows' elements kept by the reader are let go
    void Release()
    {
        try
        {
            parts.ReadMuteButton(new HashSet<nint>());
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            HostLog.Write("letting go of the mute button failed: " + e.Message);
        }
    }

    void Follow(SwitchedSource source, DateTime now)
    {
        // asking who holds the microphone walks every process and session: every other tick
        if (ticks++ % 2 == 0)
        {
            var kept = rule.Update(parts.Held!(), now);
            bool on;
            lock (state) on = overridden;
            // an opened one that stopped delivering (unplugged) is asked about again
            var want = kept ?? (!on ? null : opened is not null && !source.Stalled ? opened : parts.DefaultDevice());
            lock (state)
            {
                wanted = want;
                pending = want is null && rule.Waiting;
            }
        }
        if (wanted is null)
        {
            // also one that did not open: it is no longer missed
            if (opened is not null || source.Stalled)
            {
                var summary = Summary(source);
                source.Close();
                opened = null;
                HostLog.Write("meeting microphone closed: the meeting app let go of it" + summary);
            }
        }
        else if (wanted != opened && now - failedAt >= RetryOpening)
        {
            var device = wanted;
            if (left) return;
            if (opened is not null) HostLog.Write($"meeting microphone changes from {source.Name}{Summary(source)}");
            sound.Opened();
            if (source.Open(() => parts.Open(device)))
            {
                opened = device;
                HostLog.Write($"meeting microphone opened: {source.Name}");
            }
            else (opened, failedAt) = (null, now);
        }
        if (source.Delivered is { } delivered && sound.Look(delivered) is { } heard) HostLog.Write("meeting microphone: " + heard);
        source.Tick();
    }

    static string Summary(SwitchedSource source) => source.Delivered is { } d ? $" ({MicrophoneSound.Summary(d)})" : "";

    // with `state` held, but for the first one
    void Apply()
    {
        voice = overridden ? VoiceOff.None
            : NoMicrophone ? VoiceOff.NoMeetingMicrophone
            : inMeeting == true ? VoiceOff.MutedInMeeting : VoiceOff.None;
        silence(user || !overridden && inMeeting == true);
    }

    /// Waits for the look at the device under way, but no longer than LeaveLimit: a late one
    /// opens nothing, changes nothing, and what it was opening is closed by the source.
    public async ValueTask DisposeAsync()
    {
        lock (state) left = true;
        timer?.Dispose();
        if (following is { } under)
        {
            try
            {
                await under.Task.WaitAsync(LeaveLimit);
            }
            catch (TimeoutException)
            {
                HostLog.Write("meeting microphone: the device is taking long, the recording stops without it");
            }
        }
        if (Interlocked.Exchange(ref reading, 1) == 1) return; // the read under way lets go
        Release();
        Volatile.Write(ref reading, 0);
    }
}
