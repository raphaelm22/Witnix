using Witnix.Audio;
using Witnix.Contracts;
using Witnix.Core.Ai;
using Witnix.Core.Meetings;
using Witnix.Core.Search;
using Witnix.Core.Recordings;
using Witnix.Core.Settings;
using Witnix.Core.VoiceProfiles;

namespace Witnix.Host;

/// What every UI connection shares: settings, the recording session, the job queue and the
/// state the UI shows. The Host is the only writer of recording folders.
/// Here the pieces are put together and calls go on to them; each says what its own lock
/// protects. Order across pieces: recordingGate first, then deletingAudio or live's, then the
/// state's lock, then the queue's; promptsGate comes before the state's too. FolderRemoval's lock
/// comes before RecordingStore's, and that one before the voice profiles'.
sealed class HostCore
{
    readonly CancellationTokenSource exit;
    readonly ISecretStore secrets;
    readonly AppPresence app;
    readonly ModelsAndDiagnostics models;
    readonly RecordingRecovery recovery;
    readonly MeetingPrompts prompts;
    readonly MeetingMicrophoneLink microphone;
    readonly MeetingDetection meetings;
    readonly RecordingLibrary library;
    readonly FolderOrganizer folders;
    readonly RecordingDeletion deletion;
    readonly HostStateStore states;
    readonly LiveRuns live;
    readonly PendingStops pendingStops;
    readonly Recorder recorder;
    readonly SemaphoreSlim recordingGate = new(1, 1);

    public AppPaths Paths { get; }
    public JobQueue Queue { get; }
    public VoiceProfileStore VoiceProfiles { get; }
    public AppSettings Settings { get; private set; }
    public JobRunner? Runner { get; set; }

    /// Set by Program; null in tests, which then record without live transcription.
    public WorkerSupervisor? Worker { get; set; }

    public event EventHandler<HostState>? StateChanged;
    public event EventHandler<LevelUpdate>? Levels;
    public event EventHandler<string>? RecordingChanged;
    public event EventHandler<LiveUpdate>? LiveTranscript;

    public HostCore(AppPaths paths, ISecretStore secrets, CancellationTokenSource exit)
    {
        this.exit = exit;
        this.secrets = secrets;
        app = new(exit);
        Paths = paths;
        Directory.CreateDirectory(paths.OwnDir);
        Settings = LoadOrImportSettings();
        Queue = new JobQueue(paths.Jobs);
        VoiceProfiles = new VoiceProfileStore(paths.VoiceProfiles);
        states = new(Queue, s => StateChanged?.Invoke(this, s));
        models = new(secrets, () => Settings, () => Worker, p => ModelsProgress?.Invoke(this, p));
        library = new(() => Settings, () => Worker, VoiceProfiles, () => State, () => recorder!.Session is not null, NotifyRecordingChanged);
        folders = new(() => Settings, NotifyRecordingChanged);
        recovery = new(exit, recordingGate, () => Settings, Enqueue, NotifyRecordingChanged);
        prompts = new(paths, () => Settings, exit, states.Update, AddNotes);
        deletion = new(() => Settings, Queue, () => State, () => states.Update(s => s), () => Runner, recordingGate, prompts,
            dir => pendingStops!.Contains(dir), NotifyRecordingChanged);
        live = new(recordingGate, () => Settings, () => Worker, () => recorder!.Session, () => State, states.Update, u => LiveTranscript?.Invoke(this, u),
            (api, device, whisperModel, language, report, ct) => models.FetchLightAsync(api, device, whisperModel, language, report, ct));
        microphone = new(() => Clocks, states.Update);
        meetings = new(app, microphone, () => Settings, () => State, states.Update, SetError, () => recorder!.Session?.RecordedNow, () => microphone.UtcNow,
            (request, meetingApp, meetingName) => recorder!.StartRecordingAsync(request, meetingApp, meetingName),
            () => recorder!.StopRecordingAsync(discard: false, cutAfterMeeting: true));
        pendingStops = new(exit, recordingGate, () => Settings, () => recorder!.Session, states.Update, meetings, recovery,
            (folder, kept) => recorder!.Concluded(folder, kept), NotifyRecordingChanged);
        recorder = new(exit, recordingGate, () => Settings, () => State, states.Update, l => Levels?.Invoke(this, l), NotifyRecordingChanged, Enqueue,
            deletion, recovery, microphone, meetings, live, pendingStops);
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
        var settings = imported?.Settings ?? AppSettings.NewInstall();
        // without a settings.json this is a new install of this app, whatever the Python app had
        settings.Transcription.Engine = TranscriptionEngine.Auto;
        settings.Transcription.LiveEngine = LiveEngine.Light;
        if (imported?.HuggingFaceToken is { } token && secrets.Get(SecretNames.HuggingFaceToken) is null)
            secrets.Set(SecretNames.HuggingFaceToken, token);
        settings.Save(Paths.Settings);
        return settings;
    }

    public void SetJob(JobState? job) => states.Update(s => s with { CurrentJob = job });
    public void SetError(string? error) => states.Update(s => s with { LastError = error });
    public void SetJobProblem(JobProblem problem) => states.Update(s => s with { JobProblem = problem });
    public void DismissError() => states.Update(s => s with { LastError = null, JobProblem = null });

    /// What was wrong with that recording no longer matters: it is transcribed again, or was deleted.
    public void ForgetJobProblem(string dir)
    {
        bool About(HostState s) => string.Equals(s.JobProblem?.RecordingDirectory, dir, StringComparison.OrdinalIgnoreCase);
        if (About(State)) states.Update(s => About(s) ? s with { JobProblem = null } : s);
    }

    public void NotifyRecordingChanged(string dir)
    {
        if (!File.Exists(Path.Combine(dir, RecordingFolder.MetadataFile))) ForgetJobProblem(dir);
        RecordingChanged?.Invoke(this, dir);
    }

    public string? HuggingFaceToken => models.HuggingFaceToken;
    public Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct) => models.CheckHuggingFaceTokenAsync(token, ct);
    public void SetHuggingFaceToken(string? token) => models.SetHuggingFaceToken(token);
    public SemaphoreSlim ModelsGate => models.ModelsGate;
    public event EventHandler<WorkerProgress>? ModelsProgress;
    public Task<ModelsStatus> GetModelsStatusAsync(bool bestQuality, CancellationToken ct) => models.GetModelsStatusAsync(bestQuality, ct);
    public Task<Gpus> GetUsableGpusAsync(CancellationToken ct) => models.GetUsableGpusAsync(ct);
    public Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct) => models.DownloadModelsAsync(ct);
    public static Task<AudioTest> TestAudioAsync(string? micId, string? outputId, CancellationToken ct) => ModelsAndDiagnostics.TestAudioAsync(micId, outputId, ct);
    public Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct) => models.GetSystemStatusAsync(ct);
    internal static string FormatSize(long bytes) => ModelsAndDiagnostics.FormatSize(bytes);

    public void SaveSettings(AppSettings settings)
    {
        settings.Save(Paths.Settings);
#if MACOS
        // the meetings' names and their end come from Teams' windows: asked when it starts to matter
        if (settings.General.AutoRecord && !Settings.General.AutoRecord) Native.Permissions.RequestAccessibility();
#endif
        Settings = settings;
    }

    public CancellationToken Exiting => exit.Token;

    public HostState State => states.State;
    public LiveTranscription? TakeLive(string dir) => live.TakeLive(dir);
    public LiveTranscription? FindLive(string dir) => live.Find(dir);
    public void KeepDraft(string dir) => live.KeepDraft(dir);
    internal string? Concluded(RecordingFolder folder, bool kept) => recorder.Concluded(folder, kept);
    internal void AddLive(string dir, LiveTranscription run) => live.AddLive(dir, run);
    public Task SetLiveTranscriptionAsync(bool on) => live.SetLiveTranscriptionAsync(on);
    public LiveUpdate? CurrentLiveTranscript() => live.CurrentLiveTranscript();
    public LiveUpdate? Draft(string dir) => live.Draft(dir);
    internal TimeSpan? LivePoll { get => live.Poll; set => live.Poll = value; }
    internal TimeSpan[] RetryDelays { get => pendingStops.RetryDelays; set => pendingStops.RetryDelays = value; }
    internal Task<bool> TryFinishPendingAsync(string dir) => pendingStops.TryFinishPendingAsync(dir);
    public Func<(ICaptureSource? System, List<ICaptureSource> Mics)>? CaptureSources { get => recorder.CaptureSources; set => recorder.CaptureSources = value; }
    internal Clocks? Clocks { get => recorder.Clocks; set => recorder.Clocks = value; }
    internal TimeSpan CloseLimit { get => recorder.CloseLimit; set => recorder.CloseLimit = value; }
    internal TimeSpan ShutdownCloseLimit { get => recorder.ShutdownCloseLimit; set => recorder.ShutdownCloseLimit = value; }
    public Task StartRecordingAsync(StartRecording request) => recorder.StartRecordingAsync(request, meetingApp: null);
    public Task DiscardRecordingAsync() => recorder.DiscardRecordingAsync();
    public Task<string?> StopRecordingAsync() => recorder.StopRecordingAsync();
    public void SetMicMuted(bool muted) => recorder.SetMicMuted(muted);
    public Task SetPausedAsync(bool paused) => recorder.SetPausedAsync(paused);
    public void SetMicGain(float gain) => recorder.SetMicGain(gain);
    public void RefreshSilentWarning() => recorder.RefreshSilentWarning();
    public Task ShutdownAsync() => recorder.ShutdownAsync();

    internal IRecycleBin RecycleBin { get => deletion.RecycleBin; set => deletion.RecycleBin = value; }
    public void Enqueue(string dir) => deletion.Enqueue(dir);
    /// What the user asked for: the request for the best quality lasts until it is met or the
    /// recording is asked for again.
    public void Enqueue(string dir, bool bestQuality) => deletion.Enqueue(dir, bestQuality);
    public DeleteResult Delete(IReadOnlyList<string> dirs) => deletion.Delete(dirs);
    public DeleteResult DeletePermanently(IReadOnlyList<string> dirs) => deletion.DeletePermanently(dirs);
    public DeleteResult DeleteAudio(IReadOnlyList<string> dirs) => deletion.DeleteAudio(dirs);
    public DeleteResult DeleteAudioPermanently(IReadOnlyList<string> dirs) => deletion.DeleteAudioPermanently(dirs);
    internal void WithJobStopped(string dir, Func<bool> delete) => deletion.WithJobStopped(dir, delete);
    internal static Task RemoveLater(string dir, TimeSpan[] waits) => FolderRemoval.RemoveLater(dir, waits);
    internal static void TakeFolder(string dir) => FolderRemoval.TakeFolder(dir);
    public FolderChange MoveToFolder(IReadOnlyList<string> dirs, string? folder) => folders.MoveToFolder(dirs, folder);
    public string CreateFolder(string folder) => folders.CreateFolder(folder);
    public int UndoMove(FolderChange change) => folders.UndoMove(change);
    public FolderTreeChange RelocateFolder(string folder, string destination, bool merge) => folders.RelocateFolder(folder, destination, merge);
    public FolderTreeChange RemoveFolder(string folder) => folders.RemoveFolder(folder);
    public FolderUndo UndoFolderChange(FolderTreeChange change) => folders.UndoFolderChange(change);

    public Task<string?> GetSelfSpeakerAsync(string dir, CancellationToken ct) => library.GetSelfSpeakerAsync(dir, ct);
    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, bool semantic, CancellationToken ct) => library.SearchAsync(query, semantic, ct);
    internal Task<List<SearchHit>> RankAsync(IReadOnlyList<string> dirs, string modelId, float[] query,
        Func<List<string>, Task<IReadOnlyList<float[]>>> embed, CancellationToken ct) => library.RankAsync(dirs, modelId, query, embed, ct);
    internal Action? SavingNames { get => library.SavingNames; set => library.SavingNames = value; }
    public void SaveSpeakerNames(string dir, IReadOnlyDictionary<string, string> names) => library.SaveSpeakerNames(dir, names);
    public void EditSegment(string dir, int index, string text) => library.EditSegment(dir, index, text);
    public void EditSegments(string dir, IReadOnlyList<SegmentEdit> edits) => library.EditSegments(dir, edits);
    public void SaveNotes(string dir, string notes, string? loaded = null) => library.SaveNotes(dir, notes, loaded);
    public void AddNotes(string dir, string? title, string author, string text) => library.AddNotes(dir, title, author, text);
    public IReadOnlyList<VoiceProfileInfo> ListVoiceProfiles() => library.ListVoiceProfiles();
    public void DeleteVoiceProfile(string name) => library.DeleteVoiceProfile(name);
    public void Rename(string dir, string name) => library.Rename(dir, name);
    public void SetTags(string dir, IReadOnlyList<string> tags) => library.SetTags(dir, tags);

    internal MeetingMicrophone? MeetingMic => microphone.MeetingMic;
    internal TimeSpan MicTick { get => microphone.MicTick; set => microphone.MicTick = value; }
    public Func<string, IReadOnlyList<string>?> AppMicrophones { get => microphone.AppMicrophones; set => microphone.AppMicrophones = value; }
    internal Func<string?> DefaultMeetingMicrophone { get => microphone.DefaultMeetingMicrophone; set => microphone.DefaultMeetingMicrophone = value; }
    internal Func<string, ICaptureSource> OpenMicrophone { get => microphone.OpenMicrophone; set => microphone.OpenMicrophone = value; }
    internal Func<IReadOnlySet<nint>, MuteButton?> ReadMuteButton { get => microphone.ReadMuteButton; set => microphone.ReadMuteButton = value; }
    internal Func<string, string> DescribeMicrophone { get => microphone.DescribeMicrophone; set => microphone.DescribeMicrophone = value; }
    internal Func<string?> DefaultForCalls { get => microphone.DefaultForCalls; set => microphone.DefaultForCalls = value; }
    public void NoteTeamsMicrophones() => microphone.NoteTeamsMicrophones();
    public static readonly TimeSpan MeetingEndCountdown = MeetingDetection.MeetingEndCountdown;
    public Task CheckMeetingEndAsync(Func<IReadOnlySet<string>> appsInMeeting) => meetings.CheckMeetingEndAsync(appsInMeeting);
    public Task CheckMeetingStartAsync(IReadOnlySet<string> meetingsStarted, IReadOnlyList<TeamsWindow> teamsWindows, IReadOnlySet<nint> callWindows, bool? teamsStream) =>
        meetings.CheckMeetingStartAsync(meetingsStarted, teamsWindows, callWindows, teamsStream);
    public bool MeetingCheckNeeded() => meetings.MeetingCheckNeeded();
    internal Task AutoStartAsync(string app, IReadOnlyList<TeamsWindow> teamsWindows, IReadOnlySet<nint> callWindows) => meetings.AutoStartAsync(app, teamsWindows, callWindows);
    public Task AnswerMeetingEndAsync(bool keepRecording) => meetings.AnswerMeetingEndAsync(keepRecording);

    internal Func<IReadOnlyList<string>> AiSearchDirectories { get => prompts.AiSearchDirectories; set => prompts.AiSearchDirectories = value; }
    internal TimeSpan PromptTimeout { get => prompts.PromptTimeout; set => prompts.PromptTimeout = value; }
    public IReadOnlyList<AiToolInfo> ListAiTools() => prompts.ListAiTools();
    public void MeetingTranscribed(string dir) => prompts.MeetingTranscribed(dir);
    public void RunPrompt(string dir, AiPrompt prompt) => prompts.RunPrompt(dir, prompt);
    public void CancelPrompt(string dir) => prompts.CancelPrompt(dir);
    public void DismissPromptAsk(string dir) => prompts.DismissPromptAsk(dir);
    public Task PromptsDone() => prompts.PromptsDone();
    internal static bool BringsNewText(RecordingFolder rec) => MeetingPrompts.BringsNewText(rec);

    internal Action<RecordingFolder>? Recovering { get => recovery.Recovering; set => recovery.Recovering = value; }
    public Task RecoverAsync() => recovery.RecoverAsync();
    internal static Task AfterRecoveryAsync(Task recovery, Func<Task> jobs) => RecordingRecovery.AfterRecoveryAsync(recovery, jobs);

    public Action? RelaunchUi { get => app.RelaunchUi; set => app.RelaunchUi = value; }
    internal TimeSpan RelaunchDelay { get => app.RelaunchDelay; set => app.RelaunchDelay = value; }
    internal Func<TimeSpan, Task> RelaunchWait { get => app.RelaunchWait; set => app.RelaunchWait = value; }
    internal Task Relaunching => app.Relaunching;
    public Func<bool>? UiRunning { get => app.UiRunning; set => app.UiRunning = value; }
    public Action? OpenUiInTray { get => app.OpenUiInTray; set => app.OpenUiInTray = value; }
    public void UiConnected() => app.UiConnected();
    public void UiDisconnected(bool cleanly) => app.UiDisconnected(cleanly);
}
