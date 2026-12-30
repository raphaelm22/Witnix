using System.Reflection;
using Witnix.Contracts;
using Witnix.Core.Settings;

namespace Witnix.Host;

/// The Host's RPC surface for one UI connection; state lives in HostCore. Each connection gets
/// its own HostService so its events reach only that UI.
sealed class HostService : IHostApi, IDisposable
{
    readonly HostCore core;

    bool isUi, saidGoodbye;

    public HostService(HostCore core)
    {
        this.core = core;
        core.StateChanged += OnState;
        core.Levels += OnLevels;
        core.RecordingChanged += OnRecordingChanged;
        core.LiveTranscript += OnLiveTranscript;
        core.ModelsProgress += OnModelsProgress;
    }

    public event EventHandler<HostState>? StateChanged;
    public event EventHandler<LevelUpdate>? Levels;
    public event EventHandler<string>? RecordingChanged;
    public event EventHandler<LiveUpdate>? LiveTranscript;
    public event EventHandler<WorkerProgress>? ModelsProgress;

    public Task<HostHello> HelloAsync(int contractVersion, ClientKind client = ClientKind.Tool, CancellationToken ct = default)
    {
        if (contractVersion != Ipc.ContractVersion)
            throw new Ipc.VersionMismatchException(Ipc.ContractVersion, contractVersion);
        if (client == ClientKind.App && !isUi)
        {
            isUi = true;
            core.UiConnected();
        }
        return Task.FromResult(new HostHello(Ipc.ContractVersion, AppVersion, Environment.ProcessId));
    }

    public Task<HostState> GetStateAsync(CancellationToken ct = default) => Task.FromResult(core.State);

    public Task<AudioDevices> ListDevicesAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        static List<AudioEndpoint> Map(IEnumerable<Native.AudioDevice> d) => d.Select(x => new AudioEndpoint(x.Id, x.Name, x.IsDefault)).ToList();
        return new AudioDevices(Map(Native.AudioDevices.Microphones()), Map(Native.AudioDevices.Outputs()));
    }, ct);

    public Task<IReadOnlyList<AudioAppInfo>> ListAppsAsync(CancellationToken ct = default) => Task.Run(() =>
        (IReadOnlyList<AudioAppInfo>)Native.AudioApps.List()
            .Select(a => new AudioAppInfo(a.Name, a.ProcessIds, a.Active, Native.AudioApps.ConferencingApps.Contains(a.Name))).ToList(), ct);

    public async Task StartRecordingAsync(StartRecording request, CancellationToken ct = default)
    {
        try
        {
            await core.StartRecordingAsync(request);
        }
        catch (Audio.AudioRefusedException e)
        {
            throw new StreamJsonRpc.LocalRpcException(e.Message, e) { ErrorCode = HostErrors.AudioRefused };
        }
    }

    public Task<string?> StopRecordingAsync(CancellationToken ct = default) => core.StopRecordingAsync();
    public Task DiscardRecordingAsync(CancellationToken ct = default) => core.DiscardRecordingAsync();

    public Task SetMicMutedAsync(bool muted, CancellationToken ct = default) => Run(() => core.SetMicMuted(muted));
    public Task SetPausedAsync(bool paused, CancellationToken ct = default) => core.SetPausedAsync(paused);
    public Task SetMicGainAsync(float gain, CancellationToken ct = default) => Run(() => core.SetMicGain(gain));
    public Task AnswerMeetingEndAsync(bool keepRecording, CancellationToken ct = default) => core.AnswerMeetingEndAsync(keepRecording);
    public Task DismissErrorAsync(CancellationToken ct = default) => Run(core.DismissError);
    public Task EnqueueAsync(string recordingDirectory, bool bestQuality = false, CancellationToken ct = default) => Run(() => core.Enqueue(recordingDirectory, bestQuality));
    public Task CancelJobAsync(CancellationToken ct = default) => Run(() => core.Runner?.CancelByUser());

    public Task<IReadOnlyList<Core.Search.SearchHit>> SearchAsync(string query, bool semantic, CancellationToken ct = default) =>
        core.SearchAsync(query, semantic, ct);

    public Task SaveSpeakerNamesAsync(string recordingDirectory, IReadOnlyDictionary<string, string> names, CancellationToken ct = default) =>
        Task.Run(() => core.SaveSpeakerNames(recordingDirectory, names), ct);

    public Task EditSegmentAsync(string recordingDirectory, int index, string text, CancellationToken ct = default) =>
        Task.Run(() => core.EditSegment(recordingDirectory, index, text), ct);

    public Task EditSegmentsAsync(string recordingDirectory, IReadOnlyList<SegmentEdit> edits, CancellationToken ct = default) =>
        Task.Run(() => core.EditSegments(recordingDirectory, edits), ct);

    public Task SaveNotesAsync(string recordingDirectory, string notes, string? loaded = null, CancellationToken ct = default) =>
        Task.Run(() => core.SaveNotes(recordingDirectory, notes, loaded), ct);

    public Task AddNotesAsync(string recordingDirectory, string? title, string author, string text, CancellationToken ct = default) =>
        Task.Run(() => core.AddNotes(recordingDirectory, title, author, text), ct);

    public Task<IReadOnlyList<AiToolInfo>> ListAiToolsAsync(CancellationToken ct = default) => Task.Run(core.ListAiTools, ct);
    public Task RunPromptAsync(string recordingDirectory, Core.Ai.AiPrompt prompt, CancellationToken ct = default) =>
        Run(() => core.RunPrompt(recordingDirectory, prompt));
    public Task CancelPromptAsync(string recordingDirectory, CancellationToken ct = default) => Run(() => core.CancelPrompt(recordingDirectory));
    public Task DismissPromptAskAsync(string recordingDirectory, CancellationToken ct = default) => Run(() => core.DismissPromptAsk(recordingDirectory));

    public Task<long> GetMeetingWindowAsync(CancellationToken ct = default) =>
        Task.Run(() => (long)Native.MeetingWindows.FindMeetingWindow(), ct);

    public Task<string?> GetSelfSpeakerAsync(string recordingDirectory, CancellationToken ct = default) => core.GetSelfSpeakerAsync(recordingDirectory, ct);
    public Task<LiveUpdate?> GetLiveTranscriptAsync(CancellationToken ct = default) => Task.FromResult(core.CurrentLiveTranscript());
    public Task<LiveUpdate?> GetDraftAsync(string recordingDirectory, CancellationToken ct = default) => Task.FromResult(core.Draft(recordingDirectory));
    public Task SetLiveTranscriptionAsync(bool on, CancellationToken ct = default) => core.SetLiveTranscriptionAsync(on);

    public Task<IReadOnlyList<VoiceProfileInfo>> ListVoiceProfilesAsync(CancellationToken ct = default) => Task.Run(core.ListVoiceProfiles, ct);
    public Task DeleteVoiceProfileAsync(string name, CancellationToken ct = default) => Task.Run(() => core.DeleteVoiceProfile(name), ct);
    public Task<IReadOnlyList<StatusCheck>> GetSystemStatusAsync(CancellationToken ct = default) => core.GetSystemStatusAsync(ct);

    public Task RenameRecordingAsync(string recordingDirectory, string name, CancellationToken ct = default) =>
        Task.Run(() => core.Rename(recordingDirectory, name), ct);

    public Task SetTagsAsync(string recordingDirectory, IReadOnlyList<string> tags, CancellationToken ct = default) =>
        Task.Run(() => core.SetTags(recordingDirectory, tags), ct);

    public Task<FolderChange> MoveToFolderAsync(IReadOnlyList<string> recordingDirectories, string? folder, CancellationToken ct = default) =>
        Task.Run(() => core.MoveToFolder(recordingDirectories, folder), ct);

    public Task<int> UndoMoveAsync(FolderChange change, CancellationToken ct = default) =>
        Task.Run(() => core.UndoMove(change), ct);

    public Task<string> CreateFolderAsync(string folder, CancellationToken ct = default) =>
        Task.Run(() => core.CreateFolder(folder), ct);

    public Task<FolderTreeChange> RelocateFolderAsync(string folder, string destination, bool merge, CancellationToken ct = default) =>
        Task.Run(() => core.RelocateFolder(folder, destination, merge), ct);

    public Task<FolderTreeChange> RemoveFolderAsync(string folder, CancellationToken ct = default) =>
        Task.Run(() => core.RemoveFolder(folder), ct);

    public Task<FolderUndo> UndoFolderChangeAsync(FolderTreeChange change, CancellationToken ct = default) =>
        Task.Run(() => core.UndoFolderChange(change), ct);

    public Task<DeleteResult> DeleteRecordingsAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Task.Run(() => core.Delete(recordingDirectories), ct);

    public Task<DeleteResult> DeletePermanentlyAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Task.Run(() => core.DeletePermanently(recordingDirectories), ct);

    public Task<DeleteResult> DeleteAudioAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Task.Run(() => core.DeleteAudio(recordingDirectories), ct);

    public Task<DeleteResult> DeleteAudioPermanentlyAsync(IReadOnlyList<string> recordingDirectories, CancellationToken ct = default) =>
        Task.Run(() => core.DeleteAudioPermanently(recordingDirectories), ct);

    public Task<AppSettings> GetSettingsAsync(CancellationToken ct = default) => Task.FromResult(core.Settings);
    public Task SaveSettingsAsync(AppSettings settings, CancellationToken ct = default) => Run(() => core.SaveSettings(settings));
    public Task<bool> HasHuggingFaceTokenAsync(CancellationToken ct = default) => Task.FromResult(core.HuggingFaceToken is not null);
    public Task SetHuggingFaceTokenAsync(string? token, CancellationToken ct = default) => Run(() => core.SetHuggingFaceToken(token));
    public Task<TokenCheck> CheckHuggingFaceTokenAsync(string? token, CancellationToken ct = default) => core.CheckHuggingFaceTokenAsync(token, ct);
    public Task<ModelsStatus> GetModelsStatusAsync(bool bestQuality = false, CancellationToken ct = default) => core.GetModelsStatusAsync(bestQuality, ct);

    public Task<Gpus> GetUsableGpusAsync(CancellationToken ct = default) => core.GetUsableGpusAsync(ct);
    public Task<ModelsStatus> DownloadModelsAsync(CancellationToken ct = default) => core.DownloadModelsAsync(ct);
    public Task<AudioTest> TestAudioAsync(string? micDeviceId, string? outputDeviceId, CancellationToken ct = default) =>
        HostCore.TestAudioAsync(micDeviceId, outputDeviceId, ct);

    public Task ShutdownAsync(CancellationToken ct = default)
    {
        saidGoodbye = true;
        return core.ShutdownAsync();
    }

    static Task Run(Action a)
    {
        a();
        return Task.CompletedTask;
    }

    void OnState(object? sender, HostState s) => StateChanged?.Invoke(this, s);
    void OnLevels(object? sender, LevelUpdate l) => Levels?.Invoke(this, l);
    void OnRecordingChanged(object? sender, string dir) => RecordingChanged?.Invoke(this, dir);
    void OnLiveTranscript(object? sender, LiveUpdate u) => LiveTranscript?.Invoke(this, u);
    void OnModelsProgress(object? sender, WorkerProgress p) => ModelsProgress?.Invoke(this, p);

    public void Dispose()
    {
        if (isUi) core.UiDisconnected(cleanly: saidGoodbye);
        core.StateChanged -= OnState;
        core.Levels -= OnLevels;
        core.RecordingChanged -= OnRecordingChanged;
        core.LiveTranscript -= OnLiveTranscript;
        core.ModelsProgress -= OnModelsProgress;
    }

    internal static string AppVersion =>
        typeof(HostService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
}
