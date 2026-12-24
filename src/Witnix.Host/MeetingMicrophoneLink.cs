using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Meetings;

namespace Witnix.Host;

/// The recording's microphone follows Teams' (MeetingMicrophone); here, what it is made of.
/// Lock: none. The recording follows and leaves it under recordingGate.
sealed class MeetingMicrophoneLink(Func<Clocks?> clocks, Action<Func<HostState, HostState>> update)
{
    internal MeetingMicrophone? MeetingMic { get; private set; }

    /// How often the meeting is asked about the microphone; tests tick by hand.
    internal TimeSpan MicTick { get; set; } = TimeSpan.FromMilliseconds(250);

    /// The microphones the app is capturing from now; tests replace it, as the three below.
    public Func<string, IReadOnlyList<string>?> AppMicrophones { get; set; } = app => Native.AppAudioDevices.InUse(app, capture: true);

    /// What the user's button opens when Teams has no microphone.
    internal Func<string?> DefaultMeetingMicrophone { get; set; } = () => Native.AppAudioDevices.ForMeeting(MeetingPresence.Teams, capture: true, null);

    internal Func<string, ICaptureSource> OpenMicrophone { get; set; } = id => new Native.MicrophoneSource(id, fallback: false);

    internal Func<IReadOnlySet<nint>, MuteButton?> ReadMuteButton { get; set; } = Native.MeetingWindows.ReadMuteButton;

    public DateTime UtcNow => clocks()?.UtcNow() ?? DateTime.UtcNow;

    /// The microphone of an automatic recording of a Teams meeting; null for any other.
    public SwitchedSource? MicrophoneFor(string? meetingApp)
    {
        var awake = clocks()?.Awake ?? (() => AwakeClock.Now);
        return meetingApp == MeetingPresence.Teams ? new SwitchedSource(awake) : null;
    }

    public void FollowMeetingMicrophone(RecordingSession recording, SwitchedSource? source, bool userMuted)
    {
        var parts = new MeetingMicrophoneParts(source, source is null ? null : () => AppMicrophones(MeetingPresence.Teams),
            DefaultMeetingMicrophone, OpenMicrophone, ReadMuteButton, () => UtcNow);
        var mic = new MeetingMicrophone(parts, recording.SetMicMuted, () => update(s => MeetingMic is { } now ? s with { VoiceOff = now.Voice } : s), userMuted);
        MeetingMic = mic;
        mic.Start(MicTick);
    }

    /// Before the tracks close: nothing is opened after this.
    public async Task LeaveMeetingMicrophoneAsync()
    {
        if (MeetingMic is not { } mic) return;
        MeetingMic = null;
        await mic.DisposeAsync();
    }
}
