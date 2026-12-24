using Witnix.Contracts;
using Witnix.Core.Meetings;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// What is seen of the meetings: when one starts (and is recorded by itself), ends or gives way
/// to another, and what it is called.
/// Lock: none. The fields are written by the meeting check, and by the recording under
/// recordingGate (Started, Ended). No lock is held while it starts or stops a recording.
sealed class MeetingDetection(AppPresence presence, MeetingMicrophoneLink microphone, Func<AppSettings> settings,
    Func<HostState> state, Action<Func<HostState, HostState>> update, Action<string?> setError, Func<double?> recordedNow,
    Func<DateTime> utcNow, Func<StartRecording, string, Func<string?>, Task> start, Func<Task> stopCuttingAtTheEnd)
{
    AppSettings Settings => settings();

    /// Whether the recording in progress started by itself.
    public bool AutoStarted => autoStarted;
    /// What had been recorded when the meeting was last seen to be gone.
    public double? GoneAt => meetingGoneAt;
    /// The meeting's name, as seen so far.
    public string? Title => meetingTitle?.Best;

    /// A recording started: what was seen of an earlier one is forgotten.
    public void Started()
    {
        autoStarted = false;
        meetingGoneAt = null;
        meetingSwitch = null;
        meetingTitle = new MeetingTitleTracker();
    }

    /// The recording stopped.
    public void Ended()
    {
        meetingWatcher = null;
        meetingGoneAt = null;
    }

    public static readonly TimeSpan MeetingEndCountdown = TimeSpan.FromSeconds(60);

    MeetingEndWatcher? meetingWatcher;
    // what had been recorded when the meeting was last seen to be gone: the recording is cut there
    double? meetingGoneAt;

    /// Polled every 2 s while recording. Func: the apps in a meeting now (MeetingPresence.InProgress:
    /// on the microphone, or a Teams meeting window open). A recording that started by itself
    /// (AutoRecord) also stops by itself, without asking.
    public async Task CheckMeetingEndAsync(Func<IReadOnlySet<string>> appsInMeeting)
    {
        var s = state();
        var autoStop = autoStarted && Settings.General.AutoRecord;
        if (s.Recording != RecordingStatus.Recording || !(Settings.General.MeetingEndPrompt || autoStop))
        {
            meetingWatcher = null;
            meetingGoneAt = null;
            return;
        }
        if (s.MeetingEnd is { } prompt)
        {
            if (appsInMeeting().Count > 0) meetingGoneAt = null; // joined again: nothing to cut
            if (DateTime.UtcNow >= prompt.DeadlineUtc) await StopAtMeetingEndAsync(); // nobody answered
            return;
        }
        var grace = TimeSpan.FromSeconds(Math.Clamp(Settings.General.MeetingEndDelay, GeneralSettings.MinMeetingEndDelay, GeneralSettings.MaxMeetingEndDelay));
        meetingWatcher ??= new MeetingEndWatcher(grace);
        meetingWatcher.Grace = grace;
        var apps = appsInMeeting();
        if (apps.Count > 0) meetingGoneAt = null;
        else if (meetingWatcher.Armed) meetingGoneAt ??= recordedNow();
        if (meetingWatcher.Update(apps, DateTime.UtcNow) is { } ended)
        {
            if (autoStop)
            {
                HostLog.Write($"meeting ended in {string.Join(", ", ended)}: automatic recording stopped");
                await StopAtMeetingEndAsync();
            }
            else update(st => st with { MeetingEnd = new MeetingEndPrompt(ended, DateTime.UtcNow + MeetingEndCountdown) });
        }
    }

    MeetingStartWatcher? startWatcher;
    MeetingTitleTracker? meetingTitle;
    MeetingSwitchWatcher? meetingSwitch;
    StoppedCall stoppedCall = new(MeetingSwitchWatcher.DefaultHold);
    bool autoStarted, holdingLogged;

    /// Polled every 2 s, with the apps whose meeting has begun (MeetingPresence.Started), Teams'
    /// windows and which of them are calls (TeamsCallWindows), and whether Teams' call audio is open. Idle: starts a recording when
    /// one of the chosen meeting apps has been in a meeting for a few seconds (AutoRecord).
    /// Recording: reads the meeting's name from the call windows, to name the recording at
    /// Stop; an automatic recording whose call gave way to another one ends, and the next
    /// meeting gets its own recording.
    public async Task CheckMeetingStartAsync(IReadOnlySet<string> meetingsStarted, IReadOnlyList<TeamsWindow> teamsWindows, IReadOnlySet<nint> callWindows, bool? teamsStream)
    {
        var s = state();
        var now = utcNow();
        var callBegun = teamsCall.Update(callWindows.Count > 0, teamsStream, now);
        if (s.Recording == RecordingStatus.Recording)
        {
            if (microphone.MeetingMic is { } mic) mic.CallWindows = callWindows;
            startWatcher?.Recording();
            // a Teams call still waited for is recorded after another app's meeting
            if (s.AutoStartedBy is null or MeetingPresence.Teams) pendingStart = null;
            stoppedCall.Recording(teamsWindows, callWindows);
            holdingLogged = false;
            if (Settings.General.NameFromMeeting && meetingTitle is { } title)
            {
                title.Sample(teamsWindows, callWindows);
                if (title.Best != s.MeetingName) update(st => st with { MeetingName = title.Best });
            }
            if (autoStarted && s.AutoStartedBy is { } by && meetingSwitch?.Update(teamsWindows, teamsStream, now) == true)
            {
                HostLog.Write($"another {by} meeting started: automatic recording split");
                await StopAtMeetingEndAsync();
                await AutoStartAsync(by, teamsWindows, callWindows);
            }
            return;
        }
        if (s.Recording != RecordingStatus.Idle) return;
        if (!Settings.General.AutoRecord)
        {
            startWatcher = null;
            pendingStart = null;
            return;
        }
        if (stoppedCall.Holds(teamsWindows, teamsStream, now) && meetingsStarted.Contains(MeetingPresence.Teams))
        {
            // the call the recording stopped in, still going on: Continue records more of it
            if (!holdingLogged) HostLog.Write("the Teams call the recording stopped in goes on: not recording it again until it is left");
            holdingLogged = true;
            meetingsStarted = meetingsStarted.Where(a => a != MeetingPresence.Teams).ToHashSet(StringComparer.Ordinal);
        }
        startWatcher ??= new MeetingStartWatcher(MeetingStartWatcher.DefaultHold);
        if (startWatcher.Update(meetingsStarted, Settings.General.AutoRecordApps, now) is { } started) pendingStart = started;
        if (pendingStart != MeetingPresence.Teams) otherStartWatcher = null;
        if (pendingStart is not { } app) return;
        if (!meetingsStarted.Contains(app))
        {
            // it was a ring or a notification, not a call; or the pre-join screen let go for a
            // moment, and the watcher starts afresh to see the call when it comes
            pendingStart = null;
            startWatcher = null;
            return;
        }
        // Teams must be on the microphone before Witnix: nothing starts on the "ready to join?"
        // screen, however long it stays
        if (app == MeetingPresence.Teams && !callBegun)
        {
            // another app's meeting is not held back by it
            otherStartWatcher ??= new MeetingStartWatcher(MeetingStartWatcher.DefaultHold);
            var others = Settings.General.AutoRecordApps.Where(a => a != MeetingPresence.Teams).ToList();
            if (otherStartWatcher.Update(meetingsStarted, others, now) is not { } other)
            {
                if (!waitingLogged) HostLog.Write($"meeting seen in {app}: waiting for the call before recording");
                waitingLogged = true;
                return;
            }
            app = other;
        }
        if (app == pendingStart) pendingStart = null;
        waitingLogged = false;
        await AutoStartAsync(app, teamsWindows, callWindows);
    }

    TeamsCallBegun teamsCall = new(TeamsCallBegun.DefaultUnrecognized);
    string? pendingStart;
    MeetingStartWatcher? otherStartWatcher; // the other apps, while Teams waits for its call
    bool waitingLogged;

    /// The meeting check is only needed while recording (the end, the name, a switch) or to
    /// start recording automatically; idle with that off, it does not run.
    public bool MeetingCheckNeeded()
    {
        if (state().Recording != RecordingStatus.Idle || Settings.General.AutoRecord) return true;
        startWatcher = null; // what it was seeing is forgotten: it starts afresh
        stoppedCall = new(MeetingSwitchWatcher.DefaultHold);
        teamsCall = new(TeamsCallBegun.DefaultUnrecognized);
        return false;
    }

    internal async Task AutoStartAsync(string app, IReadOnlyList<TeamsWindow> teamsWindows, IReadOnlySet<nint> callWindows)
    {
        // in the tray, not the window: in a screen share, the window would show the recordings
        if (presence.UiRunning?.Invoke() == false && presence.OpenUiInTray is { } openUi)
        {
            HostLog.Write("meeting started with the app closed: opening Witnix in the tray to show the recording");
            openUi();
        }
        try
        {
            // said in the recording's first state: the app must not take it for one started by hand
            await start(AutoRecordRequest(app), app, () =>
            {
                if (!Settings.General.NameFromMeeting) return null;
                meetingTitle?.Sample(teamsWindows, callWindows);
                return meetingTitle?.Best;
            });
            autoStarted = true;
            if (microphone.MeetingMic is { } mic) mic.CallWindows = callWindows;
            meetingSwitch = app == MeetingPresence.Teams && MeetingSwitchWatcher.CallWindow(teamsWindows) is { } call
                ? new MeetingSwitchWatcher(call.Handle, MeetingSwitchWatcher.DefaultHold, call.Title) : null;
            HostLog.Write($"meeting started in {app}: recording automatically");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            HostLog.Write("automatic recording could not start: " + e.Message);
            setError(e.Message);
        }
    }

    /// The meeting app's own devices: the microphone it captures from and the output it plays
    /// the call on, else Windows' defaults for calls (a listen-only meeting has no microphone
    /// open). The whole output is captured: Teams and Zoom keep the call out of per-app capture.
    /// The recording follows the app when it moves to another device (a headset connects).
    static StartRecording AutoRecordRequest(string app) =>
        new(Native.AppAudioDevices.ForMeeting(app, capture: true, null), null, Native.AppAudioDevices.ForMeeting(app, capture: false, null), CaptureSystem: true);

    /// Names a recording after the Teams meeting seen while it ran, unless it already has a name
    /// (a continued recording, or one renamed while it recorded). A name that cannot be saved
    /// is only logged: the recording is kept, and transcribed, all the same.
    public void NameAfterMeeting(RecordingFolder folder, string? name)
    {
        if (name is null || !Settings.General.NameFromMeeting) return;
        try
        {
            RecordingStore.Update(folder, m => m.Name ??= name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"the recording could not be named after the meeting: {e.Message}");
        }
    }

    public async Task AnswerMeetingEndAsync(bool keepRecording)
    {
        update(s => s with { MeetingEnd = null });
        if (keepRecording) meetingGoneAt = null;
        else await StopAtMeetingEndAsync();
    }

    /// A stop nobody asked for: there is no caller to tell that it failed, so the state does.
    async Task StopAtMeetingEndAsync()
    {
        try
        {
            await stopCuttingAtTheEnd();
        }
        catch (IOException e)
        {
            setError(e.Message);
        }
    }
}
