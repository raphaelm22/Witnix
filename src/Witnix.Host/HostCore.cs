using System.Collections.Concurrent;
using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.IO;
using Witnix.Core.Meetings;
using Witnix.Core.Search;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host;

/// What every UI connection shares: settings, the recording session, the job queue and the
/// state the UI shows. The Host is the only writer of recording folders.
sealed partial class HostCore
{
    readonly CancellationTokenSource exit;
    readonly ISecretStore secrets;
    readonly Lock gate = new();
    readonly SemaphoreSlim recordingGate = new(1, 1);
    RecordingSession? session;
    HostState state = new(RecordingStatus.Idle, null, null, [], null, null, false);

    public AppPaths Paths { get; }
    public JobQueue Queue { get; }
    public VoiceProfileStore VoiceProfiles { get; }
    public AppSettings Settings { get; private set; }
    public JobRunner? Runner { get; set; }

    /// The Windows Recycle Bin, set by Program; tests never reach it.
    internal IRecycleBin RecycleBin { get; set; } = new NoRecycleBin();

    /// Set by Program; null in tests, which then record without live transcription.
    public WorkerSupervisor? Worker { get; set; }

    readonly Dictionary<string, LiveTranscription> live = new(StringComparer.OrdinalIgnoreCase);

    /// The live transcription of a recording, handed to its job once (null when there was none).
    public LiveTranscription? TakeLive(string dir)
    {
        lock (live)
        {
            if (!live.Remove(dir, out var l)) return null;
            return l;
        }
    }

    internal void AddLive(string dir, LiveTranscription run)
    {
        lock (live) live[dir] = run;
    }

    public event EventHandler<HostState>? StateChanged;
    public event EventHandler<LevelUpdate>? Levels;
    public event EventHandler<string>? RecordingChanged;
    public event EventHandler<LiveUpdate>? LiveTranscript;

    public HostCore(AppPaths paths, ISecretStore secrets, CancellationTokenSource exit)
    {
        this.exit = exit;
        this.secrets = secrets;
        Paths = paths;
        Directory.CreateDirectory(paths.OwnDir);
        Settings = LoadOrImportSettings();
        Queue = new JobQueue(paths.Jobs);
        VoiceProfiles = new VoiceProfileStore(paths.VoiceProfiles);
        state = state with { QueuedJobs = Queue.Snapshot() };
    }

    /// First run: the Python app's settings are imported once, its token moved to the credential store.
    /// Settings another program holds are waited for: defaults in their place would send
    /// recordings elsewhere, and be saved over them.
    AppSettings LoadOrImportSettings()
    {
        for (var logged = false; ; logged = true)
        {
            try
            {
                return ReadOrImportSettings();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!logged) HostLog.Write("settings cannot be read, waiting for them: " + e.Message);
                if (exit.Token.WaitHandle.WaitOne(1000)) throw;
            }
        }
    }

    AppSettings ReadOrImportSettings()
    {
        if (File.Exists(Paths.Settings)) return AppSettings.Load(Paths.Settings);
        var imported = SettingsImporter.Import(Paths.PythonSettings);
        var settings = imported?.Settings ?? new AppSettings();
        if (imported?.HuggingFaceToken is { } token && secrets.Get(SecretNames.HuggingFaceToken) is null)
            secrets.Set(SecretNames.HuggingFaceToken, token);
        settings.Save(Paths.Settings);
        return settings;
    }

    public HostState State
    {
        get { lock (gate) return state; }
    }

    // states reach the subscribers in the order they were made: an older one arriving last would
    // undo what the newer one said (a mute, for one)
    readonly Queue<HostState> unpublished = new();
    bool publishing;

    void Update(Func<HostState, HostState> change)
    {
        lock (gate)
        {
            state = change(state) with { QueuedJobs = Queue.Snapshot() };
            unpublished.Enqueue(state);
            if (publishing) return; // whoever is publishing takes this one too
            publishing = true;
        }
        var drained = false;
        try
        {
            while (true)
            {
                HostState next;
                lock (gate)
                {
                    if (!unpublished.TryDequeue(out next!))
                    {
                        publishing = false;
                        drained = true;
                        return;
                    }
                }
                StateChanged?.Invoke(this, next);
            }
        }
        finally
        {
            if (!drained) lock (gate) publishing = false; // a subscriber threw
        }
    }

    public void SetJob(JobState? job) => Update(s => s with { CurrentJob = job });
    public void SetError(string? error) => Update(s => s with { LastError = error });
    public void NotifyRecordingChanged(string dir) => RecordingChanged?.Invoke(this, dir);

    public string? HuggingFaceToken => secrets.Get(SecretNames.HuggingFaceToken) is { Length: > 0 } t ? t : null;

    static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(15) };

    public Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct) =>
        HuggingFaceAccess.CheckAsync(Web, string.IsNullOrWhiteSpace(token) ? HuggingFaceToken : token, ct);

    public void SetHuggingFaceToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) secrets.Delete(SecretNames.HuggingFaceToken);
        else secrets.Set(SecretNames.HuggingFaceToken, token.Trim());
    }

    public void SaveSettings(AppSettings settings)
    {
        settings.Save(Paths.Settings);
#if MACOS
        // the meetings' names and their end come from Teams' windows: asked when it starts to matter
        if (settings.General.AutoRecord && !Settings.General.AutoRecord) Native.Permissions.RequestAccessibility();
#endif
        Settings = settings;
    }

    /// What a recording captures from, when not the devices asked for; tests replace it.
    public Func<(ICaptureSource? System, List<ICaptureSource> Mics)>? CaptureSources { get; set; }

    /// Null: the machine's clocks. Tests move their own.
    internal Clocks? Clocks { get; set; }

    public async Task StartRecordingAsync(StartRecording request) => await StartRecordingAsync(request, meetingApp: null);

    /// meetingApp: see RecordingSession.Start; set when its meeting started the recording.
    /// meetingName: reads the meeting's name, for the first state to have it.
    async Task StartRecordingAsync(StartRecording request, string? meetingApp, Func<string?>? meetingName = null)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is not null) throw new InvalidOperationException("Already recording.");
            if (request.ContinueDirectory is { } continued && IsProcessing(continued))
                throw new InvalidOperationException("The recording is being transcribed: it can be continued when that ends.");
            if (request.ContinueDirectory is { } marked) RefuseWhileAudioGoes(marked);
            Directory.CreateDirectory(Settings.Output.Directory);
            var meetingMic = MicrophoneFor(meetingApp);
            try
            {
                session = RecordingSession.Start(Settings.Output.Directory, request, l => Levels?.Invoke(this, l), meetingApp, CaptureSources, Clocks, meetingMic);
            }
            catch (Exception e)
            {
                HostLog.Write($"recording failed to start, 0x{e.GetBaseException().HResult:X8}: {e.Message}");
                throw;
            }
            discardedParts.Remove(session.CaptureDirectory); // a new part, in the folder of one discarded before
            session.SetMicGain((float)Settings.Audio.MicGain);
            // live transcription waits to be asked for (a button, or the MCP server for the user):
            // it keeps the Worker and its models in memory for the whole meeting
            FollowMeetingMicrophone(session, meetingMic, Settings.Audio.MicMuteOnStart);
            if (session.IsContinuation) NotifyRecordingChanged(session.Folder.Directory);
            autoStarted = false;
            meetingGoneAt = null;
            meetingSwitch = null;
            meetingTitle = new MeetingTitleTracker();
            var name = meetingName?.Invoke();
            Update(s => s with { Recording = RecordingStatus.Recording, RecordingDirectory = session.Folder.Directory, RecordingStartedUtc = session.StartedUtc, SystemAudioSilent = false, SystemStalled = false, DiskWrite = DiskWrite.Ok, LiveTranscribing = false, AutoStartedBy = meetingApp, MeetingName = name, RecordingMic = session.Mic, RecordingOutput = session.Output, PausedAtUtc = null, PausedSeconds = 0, MicMuted = Settings.Audio.MicMuteOnStart, VoiceOff = MeetingMic!.Voice });
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// Live transcription of the recording in progress, on or off. On: a run starts (or carries
    /// on from where an earlier one was turned off), catching up from the start of the recording.
    /// Off: the run stops at its next batch; what it produced still spares the job that work.
    public async Task SetLiveTranscriptionAsync(bool on)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is null) throw new InvalidOperationException("Nothing is being recorded.");
            var dir = session.Folder.Directory;
            LiveTranscription? current;
            lock (live) live.TryGetValue(dir, out current);
            if (!on)
            {
                current?.Stop();
                Update(s => s with { LiveTranscribing = false });
                return;
            }
            if (Worker is not { } w) throw new InvalidOperationException("Live transcription is not available.");
            if (current is { Stopped: false }) return;
            var resume = current?.Snapshot; // what a run that gave up had done counts too
            var run = new LiveTranscription(dir, session.CaptureDirectory, session.Offset, ct => w.AcquireAsync(ct),
                Settings.Transcription.ModelLanguage(), JobRunner.DeviceFor(Settings), resume, Settings.Transcription.Model);
            run.Updated += u => LiveTranscript?.Invoke(this, u);
            _ = run.Running.ContinueWith(_ =>
            {
                if (run.Failed is not { } e) return;
                HostLog.Write("live transcription failed, the recording will be transcribed after Stop: " + e.Message);
                Update(s => string.Equals(s.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase) ? s with { LiveTranscribing = false } : s);
            }, TaskScheduler.Default);
            lock (live) live[dir] = run;
            Update(s => s with { LiveTranscribing = true });
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// Stops the recording and deletes it, asked for by the user: nothing is kept or queued.
    public async Task DiscardRecordingAsync() => await StopRecordingAsync(discard: true);

    // an automatic recording stopped by hand after its call is over ends where the call did
    public Task<string?> StopRecordingAsync() => StopRecordingAsync(discard: false, cutAfterMeeting: autoStarted);

    async Task<string?> StopRecordingAsync(bool discard, bool cutAfterMeeting = false)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is null) return null;
            Update(s => s with { Recording = RecordingStatus.Stopping });
            var current = session;
            session = null;
            current.AskStop(); // the stop's time is now, however long the microphone takes to be let go
            await LeaveMeetingMicrophoneAsync();
            LiveTranscription? liveRun;
            lock (live) live.TryGetValue(current.Folder.Directory, out liveRun);
            liveRun?.Stop();
            var kept = false;
            double? keep = null;
            using var giveUp = new CancellationTokenSource();
            lock (gate)
            {
                closingTracks = giveUp;
                giveUp.CancelAfter(quitting ? ShutdownCloseLimit : CloseLimit);
            }
            current.GiveUp = giveUp.Token;
            // before anything is deleted: a part that cannot be dropped now is never joined
            if (discard && current.IsContinuation) MarkDiscarded(current.CaptureDirectory);
            try
            {
                keep = cutAfterMeeting && !discard ? meetingGoneAt : null;
                if (keep is { } seconds) liveRun?.CutAt(seconds);
                kept = await current.StopAsync(discard ? int.MaxValue : Settings.General.MinRecordingLength, keep);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                HostLog.Write($"stop failed, {current.Folder.Name} {(discard ? "is discarded all the same" : "is left open")}: {e.GetType().Name}: {e.Message}");
                if (discard) DiscardAfterFailedStop(current);
                else
                {
                    var message = current.IsContinuation
                        ? "The new part could not be added to the recording because its audio file is in use. The part is kept and is added shortly, or at the latest the next time Witnix starts."
                        : "The recording could not be saved: a file is in use or the disk is full. The audio is kept and the recording is saved shortly, or at the latest the next time Witnix starts.";
                    // what the meeting said is kept for later: the next recording replaces it here
                    pendingStops[current.Folder.Directory] = new(current, keep, meetingTitle?.Best, message);
                    NotifyRecordingChanged(current.Folder.Directory);
                    _ = RetryPendingStopAsync(current.Folder.Directory);
                    throw new IOException(message, e);
                }
            }
            finally
            {
                lock (gate) closingTracks = null;
                // named before the app hears of the stop: its title does not go back to the date
                // for a moment (the app shows the meeting's name until then)
                if (kept) NameAfterMeeting(current.Folder, meetingTitle?.Best);
                Update(s => s with { Recording = RecordingStatus.Idle, RecordingDirectory = null, RecordingStartedUtc = null, MeetingEnd = null, MicStalled = false, SystemStalled = false, LiveTranscribing = false, AutoStartedBy = null, MeetingName = null, RecordingMic = null, RecordingOutput = null, PausedAtUtc = null, PausedSeconds = 0, MicMuted = false, VoiceOff = VoiceOff.None,
                    DiskWrite = !discard && current.DiskWrite == DiskWrite.Lost ? DiskWrite.Lost : DiskWrite.Ok });
                meetingWatcher = null;
                meetingGoneAt = null;
            }
            if (discard)
            {
                // a new recording's folder goes (a continued one stays as it was)
                lock (live) live.Remove(current.Folder.Directory);
                if (!current.IsContinuation) DiscardFolder(current.Folder.Directory);
                HostLog.Write($"recording discarded by the user: {current.Folder.Name}");
                NotifyRecordingChanged(current.Folder.Directory);
                return null;
            }
            return Concluded(current.Folder, kept);
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// What follows a recording's Stop. Not kept (too short): a new recording's folder went (the
    /// list drops it), a continued one is as it was before the part.
    string? Concluded(RecordingFolder folder, bool kept)
    {
        var dir = folder.Directory;
        if (!kept)
            lock (live) live.Remove(dir);
        NotifyRecordingChanged(dir);
        if (!kept) return null;
        var duration = folder.ReadMetadata(retry: true)?.Duration ?? 0;
        if (Settings.General.AutoTranscribe && duration >= Settings.Transcription.MinDuration) Enqueue(dir);
        return dir;
    }

    /// Discarding does not depend on the recording having been mixed or saved. The tracks are
    /// closed by now.
    void DiscardAfterFailedStop(RecordingSession current)
    {
        if (!current.IsContinuation) return; // the whole folder goes, as in any discard
        DiscardFolder(current.CaptureDirectory);
        try
        {
            RecordingStore.Update(current.Folder, m => { if (m.IsContinuing) m.DropPart(); });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"the discarded part of {current.Folder.Name} is still listed: {e.Message}");
            _ = RetryPendingStopAsync(current.Folder.Directory);
        }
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
        var s = State;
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
        else if (meetingWatcher.Armed) meetingGoneAt ??= session?.RecordedNow;
        if (meetingWatcher.Update(apps, DateTime.UtcNow) is { } ended)
        {
            if (autoStop)
            {
                HostLog.Write($"meeting ended in {string.Join(", ", ended)}: automatic recording stopped");
                await StopAtMeetingEndAsync();
            }
            else Update(st => st with { MeetingEnd = new MeetingEndPrompt(ended, DateTime.UtcNow + MeetingEndCountdown) });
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
        var s = State;
        var now = UtcNow;
        var callBegun = teamsCall.Update(callWindows.Count > 0, teamsStream, now);
        if (s.Recording == RecordingStatus.Recording)
        {
            if (MeetingMic is { } mic) mic.CallWindows = callWindows;
            startWatcher?.Recording();
            pendingStart = null;
            stoppedCall.Recording(teamsWindows, callWindows);
            holdingLogged = false;
            if (Settings.General.NameFromMeeting && meetingTitle is { } title)
            {
                title.Sample(teamsWindows, callWindows);
                if (title.Best != s.MeetingName) Update(st => st with { MeetingName = title.Best });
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
        pendingStart = null;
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
        if (State.Recording != RecordingStatus.Idle || Settings.General.AutoRecord) return true;
        startWatcher = null; // what it was seeing is forgotten: it starts afresh
        stoppedCall = new(MeetingSwitchWatcher.DefaultHold);
        teamsCall = new(TeamsCallBegun.DefaultUnrecognized);
        return false;
    }

    /// Whether the app's window process is running; set by Program (tests leave it null). The
    /// MCP server can start the Host on its own, and a meeting is never recorded unseen.
    public Func<bool>? UiRunning { get; set; }

    /// Starts the app in the tray, its window hidden; set by Program (tests leave it null).
    public Action? OpenUiInTray { get; set; }

    internal async Task AutoStartAsync(string app, IReadOnlyList<TeamsWindow> teamsWindows, IReadOnlySet<nint> callWindows)
    {
        // in the tray, not the window: in a screen share, the window would show the recordings
        if (UiRunning?.Invoke() == false && OpenUiInTray is { } openUi)
        {
            HostLog.Write("meeting started with the app closed: opening Witnix in the tray to show the recording");
            openUi();
        }
        try
        {
            // said in the recording's first state: the app must not take it for one started by hand
            await StartRecordingAsync(AutoRecordRequest(app), app, () =>
            {
                if (!Settings.General.NameFromMeeting) return null;
                meetingTitle?.Sample(teamsWindows, callWindows);
                return meetingTitle?.Best;
            });
            autoStarted = true;
            if (MeetingMic is { } mic) mic.CallWindows = callWindows;
            meetingSwitch = app == MeetingPresence.Teams && MeetingSwitchWatcher.CallWindow(teamsWindows) is { } call
                ? new MeetingSwitchWatcher(call.Handle, MeetingSwitchWatcher.DefaultHold, call.Title) : null;
            HostLog.Write($"meeting started in {app}: recording automatically");
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            HostLog.Write("automatic recording could not start: " + e.Message);
            SetError(e.Message);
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
    void NameAfterMeeting(RecordingFolder folder, string? name)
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
        Update(s => s with { MeetingEnd = null });
        if (keepRecording) meetingGoneAt = null;
        else await StopAtMeetingEndAsync();
    }

    /// A stop nobody asked for: there is no caller to tell that it failed, so the state does.
    async Task StopAtMeetingEndAsync()
    {
        try
        {
            await StopRecordingAsync(discard: false, cutAfterMeeting: true);
        }
        catch (IOException e)
        {
            SetError(e.Message);
        }
    }

    /// Queued or being transcribed.
    bool IsProcessing(string dir) =>
        string.Equals(State.CurrentJob?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase)
        || Queue.Snapshot().Contains(dir, StringComparer.OrdinalIgnoreCase);

    /// Everything live transcription produced for the recording in progress.
    public LiveUpdate? CurrentLiveTranscript()
    {
        var dir = State.RecordingDirectory;
        if (dir is null) return null;
        LiveTranscription? run;
        lock (live) live.TryGetValue(dir, out run);
        return run is null ? null : new LiveUpdate(dir, 0, run.Result.Segments);
    }

    /// "Me" of a recording: saved by its job; worked out here for recordings processed before
    /// (or by the Python app), with the Worker comparing the microphone and system tracks.
    public async Task<string?> GetSelfSpeakerAsync(string dir, CancellationToken ct)
    {
        var rec = new RecordingFolder(dir);
        var (computed, speaker) = SelfSpeaker.Read(rec, retry: true);
        if (computed) return speaker;
        // "me" is told apart by comparing the two sides; nothing is saved, as they may come back
        if (rec.AudioPath("mic", retry: true) is null || rec.AudioPath("system", retry: true) is null) return null;
        if (Worker is null || rec.ReadTranscript(retry: true) is not { } transcript) return null;
        if (string.Equals(State.CurrentJob?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase)) return null; // its job will save it
        var segs = transcript.Segments;
        if (segs.Count == 0 || segs.All(s => s.Speaker.Length == 0)) return null;
        using var lease = await Worker.AcquireAsync(ct);
        var self = await JobRunner.PickSelfAsync(lease.Api, rec, segs.Select(s => (s.Start, s.End)).ToList(), segs.Select(s => s.Speaker).ToList(), ct);
        SelfSpeaker.Write(rec, self);
        return self;
    }

    public void SetMicMuted(bool muted)
    {
        if (session is not { } s) return;
        if (MeetingMic is { } mic) mic.SetUserMuted(muted);
        else s.SetMicMuted(muted);
        Update(st => st with { MicMuted = muted, VoiceOff = MeetingMic?.Voice ?? VoiceOff.None });
    }

    /// Pauses or resumes the recording. A meeting that ends while paused stops it as usual.
    public async Task SetPausedAsync(bool paused)
    {
        await recordingGate.WaitAsync();
        try
        {
            if (session is not { } s) throw new InvalidOperationException("Nothing is being recorded.");
            if (s.SetPaused(paused)) Update(st => st with { PausedAtUtc = s.PausedAtUtc, PausedSeconds = s.PausedSeconds });
        }
        finally
        {
            recordingGate.Release();
        }
    }
    public void SetMicGain(float gain) => session?.SetMicGain(gain);

    /// Polled while recording: per-app capture of Teams or Zoom records silence (they opt out).
    public void RefreshSilentWarning()
    {
        if (session is not { } s) return;
        s.CheckSuspension();
        if (s.PausedSeconds != State.PausedSeconds)
            Update(st => st.RecordingDirectory == s.Folder.Directory ? st with { PausedSeconds = s.PausedSeconds } : st);
        if (s.DiskWrite != State.DiskWrite) Update(st => st.RecordingDirectory == s.Folder.Directory ? st with { DiskWrite = s.DiskWrite } : st);
        if (s.SystemStalled != State.SystemStalled)
        {
            HostLog.Write(s.SystemStalled ? "warning: the system audio stopped" : "the system audio is back");
            Update(st => st with { SystemStalled = s.SystemStalled });
        }
        if (DateTime.UtcNow - s.StartedUtc > TimeSpan.FromSeconds(15) && s.SystemSilent != State.SystemAudioSilent)
            Update(st => st with { SystemAudioSilent = s.SystemSilent });
        if (s.Mic != State.RecordingMic || s.Output != State.RecordingOutput)
            Update(st => st with { RecordingMic = s.Mic, RecordingOutput = s.Output }); // followed the meeting app
        if (s.MicStalled != State.MicStalled)
        {
            HostLog.Write(s.MicStalled ? "warning: the microphone stopped delivering audio" : "the microphone is delivering audio again");
            Update(st => st with { MicStalled = s.MicStalled });
        }
    }

    public void Enqueue(string dir)
    {
        lock (deletingAudio)
        {
            RefuseWhileAudioGoes(dir);
            // it would replace the transcript of the whole meeting with that of what is left
            if (new RecordingFolder(dir).AudioDeleted(retry: true))
                throw new InvalidOperationException("The recording's audio was deleted: restore it from the Recycle Bin to transcribe it again.");
            // its tracks are not mixed yet (a stop that failed is still to be run again)
            if (pendingStops.ContainsKey(dir) || new RecordingFolder(dir).ReadMetadata(retry: true) is { IsOpen: true })
                throw new InvalidOperationException("The recording is not saved yet: it can be transcribed once it is.");
            Queue.Enqueue(dir);
        }
        Update(s => s);
    }

    IEnumerable<string> TranscribedRecordings() =>
        Directory.Exists(Settings.Output.Directory)
            ? Directory.GetDirectories(Settings.Output.Directory, RecordingFolder.Prefix + "*")
                .Where(d => File.Exists(Path.Combine(d, RecordingFolder.TranscriptFile)))
            : [];

    /// Semantic search embeds only segments not in a recording's cache yet (new or edited
    /// text), and writes the cache back: the Host is the only writer of recording folders.
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, bool semantic, CancellationToken ct)
    {
        // newest first and a few per recording: the app groups them by meeting
        if (!semantic || Worker is null)
            return await Task.Run(() => TranscriptSearch.Text(TranscribedRecordings().OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase),
                query, max: 3000, perRecording: 3, ct), ct);
        using var lease = await Worker.AcquireAsync(ct);
        var api = lease.Api;
        var q = await api.EmbedAsync([query], ct);
        return await RankAsync(TranscribedRecordings().ToList(), q.ModelId, q.Vectors[0], async texts => (await api.EmbedAsync(texts, ct)).Vectors, ct);
    }

    /// Recordings read ahead for a search; one at a time while recording, to leave it the disk.
    const int SearchReaders = 4;

    /// The best segments for a query vector, one recording at a time: only the best so far are
    /// held, never the library's texts and vectors together.
    internal async Task<List<SearchHit>> RankAsync(IReadOnlyList<string> dirs, string modelId, float[] query,
        Func<List<string>, Task<IReadOnlyList<float[]>>> embed, CancellationToken ct)
    {
        var best = new List<SearchHit>();
        for (var next = 0; next < dirs.Count;)
        {
            ct.ThrowIfCancellationRequested();
            // asked each time: a recording may start in the middle of the search
            var readers = session is null ? Math.Clamp(Environment.ProcessorCount, 1, SearchReaders) : 1;
            var batch = dirs.Skip(next).Take(readers).ToArray();
            next += batch.Length;
            var reading = batch.Select(dir => Task.Run(() => ReadForSearch(dir, modelId), ct)).ToArray();
            // taken in the order listed, which is the order that settles ties
            foreach (var read in await Task.WhenAll(reading))
            {
                if (read is not var (rec, segs, hashes, cache)) continue;
                var missing = hashes.Select((h, i) => (h, i)).Where(x => !cache.ContainsKey(x.h)).ToList();
                if (missing.Count > 0)
                {
                    var vectors = await embed(missing.Select(m => segs[m.i].Text).ToList());
                    for (var k = 0; k < missing.Count; k++) cache[missing[k].h] = vectors[k];
                }
                // keep only the current segments' vectors: edits drop the old ones
                var current = hashes.Distinct().ToDictionary(h => h, h => cache[h], StringComparer.Ordinal);
                if (missing.Count > 0 || current.Count != cache.Count) EmbeddingCache.Save(rec, modelId, current);
                best = TranscriptSearch.Best(best, TranscriptSearch.Semantic(
                    segs.Select((s, i) => (rec.Directory, i, s.Start, s.Text, current[hashes[i]])), query));
            }
        }
        return best;
    }

    /// What a search reads of a recording; null when its transcript cannot be read. Not read is
    /// not empty: an empty one would throw the recording's cache away.
    static (RecordingFolder Rec, IReadOnlyList<Transcript.Segment> Segments, List<string> Hashes, Dictionary<string, float[]> Cache)? ReadForSearch(string dir, string modelId)
    {
        var rec = new RecordingFolder(dir);
        try
        {
            if (rec.ReadTranscript(retry: true)?.Segments is not { } segs) return null;
            return (rec, segs, segs.Select(s => EmbeddingCache.Hash(s.Text)).ToList(), EmbeddingCache.Load(rec, modelId));
        }
        // JSON that is not a transcript, as in the text search
        catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or InvalidCastException)
        {
            return null;
        }
    }

    /// Set by tests, to edit between the transcript's read and its write below.
    internal Action? SavingNames { get; set; }

    public void SaveSpeakerNames(string dir, IReadOnlyDictionary<string, string> names)
    {
        var rec = new RecordingFolder(dir);
        // together with the profiles they train: a job naming speakers does not come in between
        RecordingStore.Exclusive(() =>
        {
            RecordingStore.WriteSpeakerNames(rec, names);
            if (rec.ReadTranscript(retry: true) is { } t)
            {
                SavingNames?.Invoke();
                RecordingStore.SaveTranscript(rec, t);
            }
            // only names the user typed train voice profiles (untouched auto-fills never do)
            try
            {
                if (Settings.Diarization.VoiceProfiles) RecordingVoices.TrainFromNames(rec, names, VoiceProfiles);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the names are saved; the profiles learn them the next time one is saved here
                HostLog.Write($"voice profiles not updated from {rec.Name}: {e.Message}");
            }
        });
        NotifyRecordingChanged(dir);
    }

    public void EditSegment(string dir, int index, string text) => EditSegments(dir, [new SegmentEdit(index, text)]);

    /// All of them or none, saved once: an index out of range changes nothing.
    public void EditSegments(string dir, IReadOnlyList<SegmentEdit> edits)
    {
        RecordingStore.EditTranscript(new RecordingFolder(dir), t =>
        {
            var segments = t.Segments;
            if (edits.Any(e => e.Index < 0 || e.Index >= segments.Count)) throw new ArgumentOutOfRangeException(nameof(edits));
            foreach (var (index, text) in edits)
            {
                var s = segments[index];
                if (s.OriginalText is null && s.Text != text) s.OriginalText = s.Text;
                s.Text = text;
            }
        });
        NotifyRecordingChanged(dir);
    }

    readonly Lock notesGate = new();
    readonly AddedNotes addedNotes = new(AddedNotes.DefaultWindow);

    /// The notes as the app saves them. A block an agent added that the app had not read yet
    /// when it saved (not in `loaded`) is kept; one it had read is the user's to edit or remove.
    public void SaveNotes(string dir, string notes, string? loaded = null)
    {
        lock (notesGate)
        {
            notes = addedNotes.Keep(dir, notes, loaded, DateTime.UtcNow);
            AtomicFile.WriteAllText(new RecordingFolder(dir).PathOf(RecordingFolder.NotesFile), notes);
        }
        NotifyRecordingChanged(dir);
    }

    /// An agent's notes, after the ones there (MeetingNotes); the app reloads them.
    public void AddNotes(string dir, string? title, string author, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("There is no text to add.");
        if (text.Length > MeetingNotes.MaxText) throw new ArgumentException($"The text is too long: at most {MeetingNotes.MaxText:N0} characters.");
        var folder = new RecordingFolder(dir);
        if (folder.LoadMetadata() is null) throw new InvalidOperationException("Not a recording: " + dir);
        lock (notesGate)
        {
            var path = folder.PathOf(RecordingFolder.NotesFile);
            var notes = File.Exists(path) ? File.ReadAllText(path) : "";
            var block = MeetingNotes.Block(title, author, DateTime.Now, text);
            AtomicFile.WriteAllText(path, MeetingNotes.Append(notes, block));
            addedNotes.Added(dir, block, DateTime.UtcNow);
        }
        HostLog.Write($"notes added by {author}: {folder.Name}");
        NotifyRecordingChanged(dir);
    }

    public IReadOnlyList<VoiceProfileInfo> ListVoiceProfiles() =>
        VoiceProfiles.Summary().Select(p => new VoiceProfileInfo(p.Name, p.Recordings)).ToList();

    public void DeleteVoiceProfile(string name) => VoiceProfiles.DeleteProfile(name);

    /// Help > System status: what works, what is missing and what to do about it.
    /// One model download at a time: the first-run guide's and a job's would write the same files.
    public SemaphoreSlim ModelsGate { get; } = new(1, 1);

    public event EventHandler<WorkerProgress>? ModelsProgress;

    public async Task<ModelsStatus> GetModelsStatusAsync(CancellationToken ct)
    {
        if (Worker is null) throw new InvalidOperationException("No Worker.");
        using var lease = await Worker.AcquireAsync(ct);
        return await lease.Api.GetModelsStatusAsync(JobRunner.DeviceFor(Settings), Settings.Transcription.Model, ct);
    }

    /// What the settings need: transcription always; speakers when on and the PLDA is there or a
    /// token can fetch it. When only the speaker models fail, the transcription ones are still
    /// fetched, then that failure is reported.
    public async Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct)
    {
        if (Worker is null) throw new InvalidOperationException("No Worker.");
        await ModelsGate.WaitAsync(ct);
        void Forward(object? sender, WorkerProgress p)
        {
            if (p.Stage == WorkerStage.Download) ModelsProgress?.Invoke(this, p);
        }
        Worker.Progress += Forward;
        try
        {
            using var lease = await Worker.AcquireAsync(ct);
            var api = lease.Api;
            var device = JobRunner.DeviceFor(Settings);
            var token = HuggingFaceToken;
            var status = await api.GetModelsStatusAsync(device, Settings.Transcription.Model, ct);
            var diarize = Settings.Diarization.Enabled && (status.Models.Any(m => m.Name == "plda" && m.Present) || token is not null);
            try
            {
                return await api.EnsureModelsAsync(diarize, token, device, Settings.Transcription.Model, ct);
            }
            catch (StreamJsonRpc.RemoteInvocationException e) when (diarize)
            {
                HostLog.Write($"speaker models unavailable: {e.Message}");
                await api.EnsureModelsAsync(false, token, device, Settings.Transcription.Model, ct);
                throw new InvalidOperationException(e.Message, e);
            }
        }
        finally
        {
            Worker.Progress -= Forward;
            ModelsGate.Release();
        }
    }

    /// Opens both sides as a recording would and listens for a few seconds.
    public static async Task<AudioTest> TestAudioAsync(string? micId, string? outputId, CancellationToken ct)
    {
        static async Task<(float Peak, string? Error, bool Refused)> Listen(Func<ICaptureSource> make, CancellationToken ct)
        {
            float peak = 0;
            try
            {
                using var source = make();
                source.Samples += s =>
                {
                    var p = 0f;
                    foreach (var x in s) p = Math.Max(p, Math.Abs(x));
                    if (p > Volatile.Read(ref peak)) Volatile.Write(ref peak, p);
                };
                await Task.Run(source.Start, ct);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), ct);
                }
                finally
                {
                    source.Stop();
                }
                return (Math.Min(1f, peak), null, false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                HostLog.Write($"audio test: {e}");
                return (0, e.Message, e is AudioRefusedException);
            }
        }
        var mic = Listen(() => new Native.MicrophoneSource(micId), ct);
        var system = Listen(() => new Native.LoopbackSource(outputId), ct);
        var (m, s) = ((await mic), (await system));
        return new AudioTest(m.Peak, m.Error, s.Peak, s.Error, m.Refused, s.Refused);
    }

    public async Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct)
    {
        var checks = new List<StatusCheck>();
        void Add(string key, CheckLevel level, string detail, params string[] args) => checks.Add(new(key, level, detail, args));

        var mics = Native.AudioDevices.Microphones();
        if (mics.Count > 0) Add("check.mic", CheckLevel.Ok, "check.value", string.Join(", ", mics.Select(m => m.Name)));
        else Add("check.mic", CheckLevel.Error, "check.mic.none");
        var outputs = Native.AudioDevices.Outputs();
        if (outputs.Count > 0) Add("check.output", CheckLevel.Ok, "check.value", string.Join(", ", outputs.Select(o => o.Name)));
        else Add("check.output", CheckLevel.Warning, "check.output.none");
#if MACOS
        Add("check.windows", CheckLevel.Ok, "check.macos", Environment.OSVersion.Version.ToString());
        var allowed = Native.Permissions.State();
        if (!allowed.Microphone) Add("check.permission.mic", CheckLevel.Warning, "check.permission.mic.off");
        if (allowed.Accessibility) Add("check.permission.windows", CheckLevel.Ok, "check.permission.on");
        else Add("check.permission.windows", CheckLevel.Warning, "check.permission.windows.off");
        if (!allowed.ScreenRecording) Add("check.permission.screen", CheckLevel.Warning, "check.permission.screen.off");
#else
        var build = Environment.OSVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (Environment.OSVersion.Version.Build >= 22000) Add("check.windows", CheckLevel.Ok, "check.windows.11", build);
        else Add("check.windows", CheckLevel.Warning, "check.windows.10", build);
#endif
        var dir = Settings.Output.Directory;
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            Add("check.folder", CheckLevel.Ok, "check.value", dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Add("check.folder", CheckLevel.Error, "check.folder.denied", dir, e.Message);
        }

        if (Worker is null) return checks;
        try
        {
            using var lease = await Worker.AcquireAsync(ct);
            var api = lease.Api;
            var devices = await api.GetDevicesAsync(ct);
            List<string> Named(string kind) => devices.Where(d => d.StartsWith(kind + ":", StringComparison.Ordinal)).Select(d => d[(kind.Length + 1)..]).ToList();
            var nvidia = Named("CUDA");
            var intel = Named("GPU");
            var apple = Named("METAL");
            switch (nvidia.Count > 0, intel.Count > 0)
            {
                case var _ when apple.Count > 0: Add("check.gpu", CheckLevel.Ok, "check.gpu.apple", string.Join(", ", apple)); break;
                case (true, true): Add("check.gpu", CheckLevel.Ok, "check.gpu.both", string.Join(", ", nvidia), string.Join(", ", intel)); break;
                case (true, false): Add("check.gpu", CheckLevel.Ok, "check.gpu.nvidia", string.Join(", ", nvidia)); break;
                case (false, true): Add("check.gpu", CheckLevel.Ok, "check.gpu.ok", string.Join(", ", intel)); break;
                default: Add("check.gpu", CheckLevel.Warning, "check.gpu.none"); break;
            }
            var models = await api.GetModelsStatusAsync(JobRunner.DeviceFor(Settings), Settings.Transcription.Model, ct);
            bool Has(string n) => models.Models.Any(m => m.Name == n && m.Present);
            // what the first transcription would download: the model, and on NVIDIA the CUDA runtime
            var missing = models.Models.Where(m => m.Name is "whisper" or "nvidia" && !m.Present).Sum(m => m.Bytes);
            if (missing == 0) Add("check.whisper", CheckLevel.Ok, "check.whisper.ok");
            else Add("check.whisper", CheckLevel.Warning, "check.whisper.download", FormatSize(missing));
            var token = HuggingFaceToken is not null;
            switch (Settings.Diarization.Enabled, Has("plda"), token)
            {
                case (false, _, _): Add("check.speakers", CheckLevel.Warning, "check.speakers.off"); break;
                case (true, true, _): Add("check.speakers", CheckLevel.Ok, "check.speakers.ok"); break;
                case (true, false, true): Add("check.speakers", CheckLevel.Ok, "check.speakers.download"); break;
                default: Add("check.speakers", CheckLevel.Warning, "check.speakers.no_token"); break;
            }
            Add("check.search", CheckLevel.Ok, Has("search") ? "check.search.ok" : "check.search.download");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Add("check.worker", CheckLevel.Error, "check.worker.failed", e.Message);
        }
        return checks;
    }

    /// "800 MB", "2.2 GB" (decimal units, as download sizes are usually given).
    internal static string FormatSize(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1e9).ToString("0.#", System.Globalization.CultureInfo.CurrentCulture) + " GB"
        : (bytes / 1e6).ToString("0", System.Globalization.CultureInfo.CurrentCulture) + " MB";

    public void Rename(string dir, string name)
    {
        var rec = new RecordingFolder(dir);
        _ = RecordingStore.Update(rec, m => m.Name = name.Trim().Length == 0 ? null : name.Trim())
            ?? throw new FileNotFoundException("The recording has no metadata.");
        NotifyRecordingChanged(dir);
    }

    public void SetTags(string dir, IReadOnlyList<string> tags)
    {
        var rec = new RecordingFolder(dir);
        _ = RecordingStore.Update(rec, m => m.Tags = RecordingMetadata.CleanTags(tags))
            ?? throw new FileNotFoundException("The recording has no metadata.");
        NotifyRecordingChanged(dir);
    }

    public FolderChange MoveToFolder(IReadOnlyList<string> dirs, string? folder)
    {
        var root = Settings.Output.Directory;
        FolderPath? target = null;
        var added = false;
        if (folder is not null)
        {
            target = FolderPath.TryCreate(folder) ?? throw new ArgumentException("Not a folder name.", nameof(folder));
            target = target.Resolve(FolderList.TryRead(root) ?? []);
            // listed before any recording says it is there; the move happens even when it cannot be
            added = TryFolderList("add", () => RecordingStore.AddFolder(root, target));
        }

        var moved = new List<FolderMove>();
        var failed = 0;
        foreach (var dir in dirs)
        {
            string? previous = null;
            var changed = false;
            if (!TryMove(dir, m =>
            {
                previous = m.StoredFolder;
                changed = !Equals(m.Folder, target);
                if (changed) m.Folder = target;
            })) failed++;
            else if (changed)
            {
                moved.Add(new FolderMove(dir, previous));
                NotifyRecordingChanged(dir);
            }
        }

        if (added && failed == dirs.Count)
        {
            TryFolderList("remove", () => { RecordingStore.RemoveFolders(root, [target!]); return true; });
            added = false;
        }
        return new FolderChange(target?.ToString(), moved, added ? [target!.ToString()] : [], failed);
    }

    /// An empty folder, in folders.json alone. One that is there already is returned as spelled.
    public string CreateFolder(string folder)
    {
        var target = FolderPath.TryCreate(folder) ?? throw new ArgumentException("Not a folder name.", nameof(folder));
        var root = Settings.Output.Directory;
        Directory.CreateDirectory(root);
        target = target.Resolve(FolderList.TryRead(root) ?? []);
        RecordingStore.AddFolder(root, target);
        // nothing to add is also "false": what counts is that it is listed now
        if (FolderList.TryRead(root)?.Contains(target) != true) throw new IOException($"{FolderList.FileName} could not be written.");
        return target.ToString();
    }

    public int UndoMove(FolderChange change)
    {
        var target = FolderPath.Parse(change.Folder);
        var failed = 0;
        foreach (var (dir, previous) in change.Moved)
        {
            var restored = false;
            // only what is still where the move put it: a later move is not taken back
            if (!TryMove(dir, m =>
            {
                restored = Equals(m.Folder, target);
                if (restored) m.StoredFolder = previous;
            })) failed++;
            else if (restored) NotifyRecordingChanged(dir);
        }
        var added = change.AddedFolders.Select(FolderPath.Parse).OfType<FolderPath>().ToList();
        if (failed == 0 && added.Count > 0)
            TryFolderList("remove", () => { RecordingStore.RemoveFolders(Settings.Output.Directory, added); return true; });
        return failed;
    }

    /// False when the recording is gone or its metadata cannot be read or written.
    static bool TryMove(string dir, Action<RecordingMetadata> change)
    {
        try
        {
            return RecordingStore.Update(new RecordingFolder(dir), change) is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"could not move {Path.GetFileName(dir)}: {e.Message}");
            return false;
        }
    }

    static bool TryFolderList(string what, Func<bool> write)
    {
        try
        {
            return write();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"could not {what} a folder in {FolderList.FileName}: {e.Message}");
            return false;
        }
    }

    /// To the Recycle Bin, the whole folder as it is, so that restoring it brings the recording back.
    public DeleteResult Delete(IReadOnlyList<string> dirs)
    {
        var ask = new List<string>();
        long going = 0; // past the bin's quota together, Windows would purge without a word
        var result = DeleteEach(dirs, dir =>
        {
            if (Directory.Exists(dir) && !RecycleBin.CanRecycle([dir], ref going)) { ask.Add(dir); return; }
            var gone = !Directory.Exists(dir);
            if (gone) Queue.Complete(dir);
            else WithJobStopped(dir, () => gone = Retrying(() => RecordingStore.Exclusive(() => RecycleBin.Recycle(dir))));
            if (gone) HostLog.Write($"recording deleted: {Path.GetFileName(dir)}");
            else ask.Add(dir);
        });
        return result with { NeedsConfirmation = ask };
    }

    /// For good: only for what the user confirmed as such.
    public DeleteResult DeletePermanently(IReadOnlyList<string> dirs) => DeleteEach(dirs, dir =>
    {
        // nothing goes while something holds a file: the recording stays whole
        WithJobStopped(dir, () =>
        {
            if (Directory.Exists(dir)) Retrying(() => EnsureNotHeld(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)));
            DeleteFolder(dir);
            return true;
        });
        HostLog.Write($"recording deleted for good: {Path.GetFileName(dir)}");
    });

    /// One that fails is reported and the others go on.
    DeleteResult DeleteEach(IReadOnlyList<string> dirs, Action<string> delete)
    {
        var errors = new List<string>();
        foreach (var dir in dirs)
        {
            if (string.Equals(dir, State.RecordingDirectory, StringComparison.OrdinalIgnoreCase)) continue; // still recording
            if (!IsRecordingFolder(dir))
            {
                HostLog.Write($"refused to delete {dir}: not a recording folder");
                errors.Add($"{dir}: not a recording folder");
                continue;
            }
            try { delete(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                HostLog.Write($"could not delete {Path.GetFileName(dir)}: {e.Message}");
                errors.Add($"{Path.GetFileName(dir)}: {e.Message}");
            }
            NotifyRecordingChanged(dir); // gone or not, the list shows what is on disk
        }
        Update(s => s);
        return new([], errors);
    }

    /// Deleting takes only a recording's folder, directly inside the recordings one.
    bool IsRecordingFolder(string dir) =>
        Path.IsPathFullyQualified(dir)
        && Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) is var full
        && Path.GetFileName(full).StartsWith(RecordingFolder.Prefix, StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(Settings.Output.Directory)), StringComparison.OrdinalIgnoreCase);

    /// Runs `delete` with the recording's job cancelled and off the queue. Unless it says the
    /// folder is gone, a job that was running or waiting goes back to the queue.
    internal void WithJobStopped(string dir, Func<bool> delete)
    {
        var queued = Queue.Snapshot().Contains(dir, StringComparer.OrdinalIgnoreCase);
        if (string.Equals(dir, State.CurrentJob?.RecordingDirectory, StringComparison.OrdinalIgnoreCase)) Runner?.CancelCurrent();
        // only what is queued: a removal the queue remembers would outlive a delete that fails
        if (queued) Queue.Complete(dir);
        CancelPrompt(dir);
        DismissPromptAsk(dir);
        var gone = false;
        try
        {
            gone = delete();
            // and what only the file has, when it could not be read yet
            if (gone) Queue.Complete(dir);
        }
        finally
        {
            if (!gone && queued) Queue.Enqueue(dir);
        }
    }

    /// What still has a file open (the player, a scanner) often lets go a moment later.
    static T Retrying<T>(Func<T> action)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 9)
            {
                Thread.Sleep(200);
            }
        }
    }

    static bool EnsureNotHeld(IEnumerable<string> files)
    {
        foreach (var file in files)
            new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
        return true;
    }

    /// Deletes a recording's folder. Its files go first, one by one (a read-only mark is cleared),
    /// and what still has one open (the player, a scanner) a moment later. A folder inside a
    /// synced one (OneDrive) can be refused for a while after its files are gone, as the sync
    /// client holds it: it is then empty, so no longer a recording, and is removed again later.
    static void DeleteFolder(string dir)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                DeleteFiles(dir);
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 9)
            {
                Thread.Sleep(200);
            }
        }
        if (TryRemove(dir)) return;
        HostLog.Write($"{Path.GetFileName(dir)} is empty but the folder is held (a sync client?): removing it later");
        RemoveLater(dir);
    }

    // the folders still to be removed: one taken again by a new part is not, whatever was planned
    static readonly HashSet<string> removing = new(StringComparer.OrdinalIgnoreCase);

    static void RemoveLater(string dir) =>
        _ = RemoveLater(dir, [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)]);

    internal static Task RemoveLater(string dir, TimeSpan[] waits)
    {
        lock (removing) removing.Add(dir);
        return Task.Run(async () =>
        {
            foreach (var wait in waits)
            {
                await Task.Delay(wait);
                lock (removing)
                {
                    if (!removing.Contains(dir)) return;
                    if (!TryRemove(dir)) continue;
                    removing.Remove(dir);
                }
                HostLog.Write($"{Path.GetFileName(dir)}: folder removed");
                return;
            }
            lock (removing) removing.Remove(dir);
            HostLog.Write($"{Path.GetFileName(dir)}: the empty folder could not be removed; delete it by hand");
        });
    }

    /// The folder, empty, for a new capture. A discarded part's has the same name: what is left
    /// of it goes now (throws while something holds it), and is not removed later.
    internal static void TakeFolder(string dir)
    {
        lock (removing)
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            removing.Remove(dir);
            Directory.CreateDirectory(dir);
        }
    }

    /// A discarded recording's folder: it never fails the discard. What stays (a file something
    /// still holds) is removed later; without its metadata it is already off the list.
    internal static void DiscardFolder(string dir)
    {
        try
        {
            DeleteFolder(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"discarded {Path.GetFileName(dir)}, but part of it is held ({e.Message}): removing it later");
            RemoveLater(dir);
        }
    }

    /// Left in a discarded continued part's folder until everything else in it is gone.
    const string DiscardedMark = "discarded";
    // for the run that could not write the mark; under recordingGate
    readonly HashSet<string> discardedParts = new(StringComparer.OrdinalIgnoreCase);

    void MarkDiscarded(string partDir)
    {
        discardedParts.Add(partDir);
        try { File.WriteAllBytes(Path.Combine(partDir, DiscardedMark), []); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write($"the discard of {Path.GetFileName(partDir)} could not be noted on disk: {e.Message}");
        }
    }

    static void DeleteFiles(string dir)
    {
        if (!Directory.Exists(dir)) return;
        // the metadata first: whatever happens next, the folder is no longer a recording
        RecordingStore.Delete(dir);
        var mark = Path.Combine(dir, DiscardedMark);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(file, mark, StringComparison.OrdinalIgnoreCase)) continue;
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        File.Delete(mark);
    }

    /// Removes the folder (and any empty ones in it); false if it is refused.
    static bool TryRemove(string dir)
    {
        try
        {
            // a recursive delete could take the mark and then fail on a held track
            if (File.Exists(Path.Combine(dir, DiscardedMark))) DeleteFiles(dir);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// How long a Stop goes on trying to write what a failing disk has not taken, for all tracks.
    internal TimeSpan CloseLimit { get; set; } = ChunkWriter.DefaultCloseLimit;
    internal TimeSpan ShutdownCloseLimit { get; set; } = TimeSpan.FromSeconds(2);
    // under gate
    CancellationTokenSource? closingTracks;
    bool quitting;

    /// Ends the Host whatever Stop does: what it could not save is on disk, and the next start
    /// finishes it. Retries still waiting are not waited for.
    public async Task ShutdownAsync()
    {
        // an OS shutdown gives little time, to a stop already waiting for the disk too
        lock (gate)
        {
            quitting = true;
            closingTracks?.CancelAfter(ShutdownCloseLimit);
        }
        try
        {
            await StopRecordingAsync();
        }
        catch (Exception e)
        {
            HostLog.Write($"stop failed while quitting, the recording is finished at the next start: {e.GetType().Name}: {e.Message}");
        }
        finally
        {
            exit.Cancel();
        }
    }

    public CancellationToken Exiting => exit.Token;

    int uiConnections;
    readonly Queue<DateTime> uiRelaunches = new();

    /// Starts the UI again; set by Program (tests leave it null).
    public Action? RelaunchUi { get; set; }

    /// The wait before the UI is started again (tests shorten it).
    internal TimeSpan RelaunchDelay { get; set; } = TimeSpan.FromSeconds(2);

    internal Func<TimeSpan, Task> RelaunchWait { get; set; } = Task.Delay;
    internal Task Relaunching { get; private set; } = Task.CompletedTask;

    public void UiConnected() => Interlocked.Increment(ref uiConnections);

    /// A UI that went away without saying goodbye crashed: it is started again (at most 3 times
    /// in 10 minutes, so a UI that cannot start does not loop), and the recording goes on.
    public void UiDisconnected(bool cleanly)
    {
        if (Interlocked.Decrement(ref uiConnections) > 0 || cleanly || exit.IsCancellationRequested || RelaunchUi is null) return;
        lock (uiRelaunches)
        {
            while (uiRelaunches.Count > 0 && DateTime.UtcNow - uiRelaunches.Peek() > TimeSpan.FromMinutes(10)) uiRelaunches.Dequeue();
            if (uiRelaunches.Count >= 3) return;
            uiRelaunches.Enqueue(DateTime.UtcNow);
        }
        Relaunching = RelaunchWait(RelaunchDelay).ContinueWith(_ =>
        {
            // the app may have reconnected by itself meanwhile
            if (Volatile.Read(ref uiConnections) <= 0) RelaunchUi?.Invoke();
        }, TaskScheduler.Default);
    }

    /// Recordings the Host was writing when it died: their provisional metadata has no end.
    /// Listed before anything can start a recording, so that the list never holds a live one.
    List<string> InterruptedRecordings()
    {
        var found = new List<string>();
        string[] dirs;
        try
        {
            var root = Settings.Output.Directory;
            if (!Directory.Exists(root))
            {
                HostLog.Write($"the recordings folder is missing or cannot be reached, nothing to recover: {root}");
                return found;
            }
            dirs = Directory.GetDirectories(root, RecordingFolder.Prefix + "*");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            HostLog.Write("recordings not listed, recovery is left for the next start: " + e.Message);
            return found;
        }
        foreach (var dir in dirs)
        {
            try
            {
                if (new RecordingFolder(dir).LoadMetadata() is { IsOpen: true }) found.Add(dir);
            }
            catch (Exception e)
            {
                HostLog.Write($"{Path.GetFileName(dir)} could not be read, recovery is left for the next start: {e.Message}");
            }
        }
        return found;
    }

    /// Set by tests to hold a recovery where it is.
    internal Action<RecordingFolder>? Recovering { get; set; }

    /// Lists the interrupted recordings now and recovers them in the background, so the pipe
    /// does not wait for any mixing. One at a time, each under the recording gate (a recording
    /// that starts meanwhile waits for at most one) and each failing on its own.
    public Task RecoverAsync()
    {
        var interrupted = InterruptedRecordings();
        return Task.Run(async () =>
        {
            foreach (var dir in interrupted)
            {
                if (exit.IsCancellationRequested) return;
                await recordingGate.WaitAsync();
                try
                {
                    var rec = new RecordingFolder(dir);
                    // deleted, or finished, while it waited its turn
                    if (rec.LoadMetadata() is not { IsOpen: true } meta) continue;
                    Recovering?.Invoke(rec);
                    FinishFromDisk(rec, meta);
                }
                catch (Exception e)
                {
                    HostLog.Write($"{Path.GetFileName(dir)} not recovered, left for the next start: {e.GetType().Name}: {e.Message}");
                    continue;
                }
                finally
                {
                    recordingGate.Release();
                }
                try
                {
                    NotifyRecordingChanged(dir);
                }
                catch (Exception e)
                {
                    HostLog.Write($"{Path.GetFileName(dir)} recovered, but the change was not announced: {e.GetType().Name}: {e.Message}");
                }
            }
        });
    }

    /// Starts the jobs once the recovery is over, failed or not: no job would run until a restart.
    internal static async Task AfterRecoveryAsync(Task recovery, Func<Task> jobs)
    {
        try
        {
            await recovery;
        }
        catch (Exception e)
        {
            HostLog.Write($"recovery failed, the jobs run anyway: {e}");
        }
        await jobs();
    }

    /// Finishes an open recording from the tracks on disk, a continued part included: what
    /// recovery does after a crash. The caller holds the recording gate. Throws, leaving the
    /// recording open with its tracks, when the disk refuses.
    internal void FinishFromDisk(RecordingFolder rec, RecordingMetadata meta)
    {
        if (meta.IsContinuing)
        {
            RecoverPart(rec, meta);
            return;
        }
        var files = Audio.RecordingCapture.FinishTracks(rec.Directory);
        var duration = files.TryGetValue("combined", out var c) ? Audio.WavJoiner.Frames(c) / (double)Audio.AudioFile.SpeechRate : 0;
        var saved = RecordingStore.Update(rec, m =>
        {
            m.Stop(File.GetLastWriteTime(rec.Directory), duration, files);
            m.Node["recovered"] = true;
        });
        if (saved is not null && files.Count > 0 && !File.Exists(rec.PathOf(RecordingFolder.TranscriptFile))) Enqueue(rec.Directory);
    }

    /// What a Stop that failed knew, to finish as it would have: the stretches and the time of the
    /// stop are the session's.
    sealed record PendingStop(RecordingSession Session, double? KeepSeconds, string? MeetingName, string Message);

    // changed under recordingGate; Enqueue only asks
    readonly ConcurrentDictionary<string, PendingStop> pendingStops = new(StringComparer.OrdinalIgnoreCase);

    internal TimeSpan[] RetryDelays { get; set; } = [TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];

    /// A recording whose Stop failed (a file in use, a full disk) keeps its tracks and looks open:
    /// it is tried again while the Host runs, so that it does not wait for a restart.
    internal async Task RetryPendingStopAsync(string dir)
    {
        foreach (var delay in RetryDelays)
        {
            try { await Task.Delay(delay, exit.Token); } catch (OperationCanceledException) { return; }
            if (await TryFinishPendingAsync(dir)) return;
        }
        HostLog.Write($"{Path.GetFileName(dir)} is still not saved: left for the next start");
    }

    /// True when there is nothing left to try: finished now or already, or deleted.
    internal async Task<bool> TryFinishPendingAsync(string dir)
    {
        await recordingGate.WaitAsync();
        try
        {
            var rec = new RecordingFolder(dir);
            if (session?.Folder.Directory == rec.Directory) return false;
            try
            {
                if (rec.LoadMetadata() is not { IsOpen: true } meta)
                {
                    pendingStops.TryRemove(dir, out _);
                    return true;
                }
                if (pendingStops.TryGetValue(dir, out var pending))
                {
                    var kept = await Task.Run(() => pending.Session.StopAsync(Settings.General.MinRecordingLength, pending.KeepSeconds));
                    pendingStops.TryRemove(dir, out _);
                    if (kept) NameAfterMeeting(rec, pending.MeetingName);
                    Update(s => s.LastError == pending.Message ? s with { LastError = null } : s);
                    Concluded(rec, kept);
                    return true;
                }
                // a part with no Stop to run again (a discarded one)
                if (!meta.IsContinuing) return true;
                await Task.Run(() => RecoverPart(rec, meta));
            }
            catch (Exception e)
            {
                HostLog.Write($"{rec.Name} could not be saved yet: {e.GetType().Name}: {e.Message}");
                return false;
            }
            NotifyRecordingChanged(rec.Directory);
            return true;
        }
        finally
        {
            recordingGate.Release();
        }
    }

    /// A continued part the Host was writing when it died: its tracks are mixed and joined as at
    /// Stop, and the new part queued. Without audio in it, the recording is as before it.
    void RecoverPart(RecordingFolder rec, Core.Recordings.RecordingMetadata meta)
    {
        var partDir = RecordingSession.PartDirectory(rec, meta.Parts.Count);
        if (discardedParts.Contains(partDir) || File.Exists(Path.Combine(partDir, DiscardedMark)))
        {
            RecordingSession.TryDelete(partDir);
            RecordingStore.Update(rec, m => m.DropPart());
            return;
        }
        var files = Audio.RecordingCapture.FinishTracks(partDir);
        KeepUnreadableTracks(rec, partDir, meta.Parts.Count);
        if (files.Count == 0)
        {
            RecordingSession.TryDelete(partDir);
            RecordingStore.Update(rec, m => m.DropPart());
            return;
        }
        if (RecordingSession.FinishPart(rec, partDir, files, File.GetLastWriteTime(files["combined"]), m => m.Node["recovered"] = true))
            Enqueue(rec.Directory);
    }

    /// A part's folder is removed once joined: what could not be read in it moves out first.
    static void KeepUnreadableTracks(RecordingFolder rec, string partDir, int part)
    {
        foreach (var file in new[] { Audio.RecordingCapture.MicFile, Audio.RecordingCapture.Mic1RawFile, Audio.RecordingCapture.Mic2RawFile, Audio.RecordingCapture.SystemFile })
        {
            var path = Path.Combine(partDir, file);
            if (!File.Exists(path) || Audio.RecordingCapture.IsTrack(path)) continue;
            var kept = rec.PathOf($"part_{part}_{file}");
            for (var n = 2; File.Exists(kept); n++) kept = rec.PathOf($"part_{part}_{n}_{file}");
            File.Move(path, kept);
        }
    }
}
